using System.Text;
using System.Text.Json;
using System.Net.Http.Json;
using Library.Infrastructure;
using Npgsql;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace Library.Worker;

public sealed class ReservationWorker(NpgsqlDataSource dataSource, LibraryRepository repository)
{
    private const string QueueName = "reservation_requests";
    private readonly HttpClient _apiClient = new()
    {
        BaseAddress = new Uri(
            Environment.GetEnvironmentVariable("API_URL")
            ?? "http://localhost:8000"),
        Timeout = TimeSpan.FromSeconds(10),
    };
    private readonly ConnectionFactory _factory = new()
    {
        Uri = new Uri(
            Environment.GetEnvironmentVariable("RABBITMQ_URL")
            ?? "amqp://library:library@localhost:5672/%2F"),
        DispatchConsumersAsync = false,
        AutomaticRecoveryEnabled = true,
        NetworkRecoveryInterval = TimeSpan.FromSeconds(3),
    };

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        Console.WriteLine($"Worker dang lang nghe queue {QueueName}");
        await Task.WhenAll(
            DispatchOutboxAsync(cancellationToken),
            ConsumeReservationsAsync(cancellationToken));
    }

    private async Task DispatchOutboxAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                using var connection = _factory.CreateConnection();
                using var channel = connection.CreateModel();
                channel.QueueDeclare(QueueName, durable: true, exclusive: false, autoDelete: false);
                channel.ConfirmSelect();

                while (!cancellationToken.IsCancellationRequested)
                {
                    await using var dbConnection = await dataSource.OpenConnectionAsync(cancellationToken);
                    await using var transaction = await dbConnection.BeginTransactionAsync(cancellationToken);
                    var messages = await repository.GetPendingOutboxMessagesAsync(
                        dbConnection,
                        transaction,
                        cancellationToken);

                    foreach (var message in messages)
                    {
                        var body = Encoding.UTF8.GetBytes(
                            JsonSerializer.Serialize(new { reservation_id = message.ReservationId }));
                        var properties = channel.CreateBasicProperties();
                        properties.Persistent = true;
                        properties.ContentType = "application/json";
                        channel.BasicPublish("", QueueName, mandatory: true, properties, body);
                        await repository.MarkOutboxDispatchedAsync(
                            dbConnection,
                            transaction,
                            message.Id,
                            cancellationToken);
                    }

                    if (messages.Count > 0)
                    {
                        channel.WaitForConfirmsOrDie(TimeSpan.FromSeconds(10));
                    }
                    await transaction.CommitAsync(cancellationToken);
                    await Task.Delay(messages.Count == 0 ? 1000 : 100, cancellationToken);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                Console.Error.WriteLine($"Khong the day outbox vao RabbitMQ; se thu lai: {exception.Message}");
                await Task.Delay(TimeSpan.FromSeconds(3), cancellationToken);
            }
        }
    }

    private async Task ConsumeReservationsAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                using var connection = _factory.CreateConnection();
                using var channel = connection.CreateModel();
                channel.QueueDeclare(QueueName, durable: true, exclusive: false, autoDelete: false);
                channel.BasicQos(0, 1, global: false);
                var consumer = new EventingBasicConsumer(channel);
                consumer.Received += (_, delivery) =>
                {
                    ProcessMessage(channel, delivery);
                };
                channel.BasicConsume(QueueName, autoAck: false, consumer);

                while (!cancellationToken.IsCancellationRequested && connection.IsOpen)
                {
                    await Task.Delay(500, cancellationToken);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                Console.Error.WriteLine($"Mat ket noi RabbitMQ; se ket noi lai: {exception.Message}");
                await Task.Delay(TimeSpan.FromSeconds(3), cancellationToken);
            }
        }
    }

    private void ProcessMessage(IModel channel, BasicDeliverEventArgs delivery)
    {
        int reservationId;
        try
        {
            using var document = JsonDocument.Parse(delivery.Body);
            if (!document.RootElement.TryGetProperty("reservation_id", out var idElement) ||
                !idElement.TryGetInt32(out reservationId) ||
                reservationId < 1)
            {
                throw new JsonException("reservation_id phai la so nguyen duong");
            }
        }
        catch (JsonException exception)
        {
            Console.Error.WriteLine($"Message dat muon khong hop le; bo qua: {exception.Message}");
            channel.BasicNack(delivery.DeliveryTag, multiple: false, requeue: false);
            return;
        }

        try
        {
            var status = repository.ProcessReservationAsync(reservationId).GetAwaiter().GetResult();
            Console.WriteLine($"Yeu cau #{reservationId} duoc xu ly: {status}");
            NotifyApiAsync(reservationId, status).GetAwaiter().GetResult();
            channel.BasicAck(delivery.DeliveryTag, multiple: false);
        }
        catch (ResourceNotFoundException exception)
        {
            Console.Error.WriteLine($"Bo qua message: {exception.Message}");
            channel.BasicNack(delivery.DeliveryTag, multiple: false, requeue: false);
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"Xu ly yeu cau #{reservationId} that bai; se thu lai: {exception.Message}");
            channel.BasicNack(delivery.DeliveryTag, multiple: false, requeue: true);
        }
    }

    private async Task NotifyApiAsync(int reservationId, string status)
    {
        try
        {
            var response = await _apiClient.PostAsJsonAsync(
                $"/internal/reservations/{reservationId}/status",
                new ReservationStatusMessage(
                    reservationId,
                    status,
                    DateTimeOffset.UtcNow),
                new JsonSerializerOptions(JsonSerializerDefaults.Web)
                {
                    PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
                });
            response.EnsureSuccessStatusCode();
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(
                $"Khong the gui thong bao trang thai cho API: {exception.Message}");
        }
    }
}
