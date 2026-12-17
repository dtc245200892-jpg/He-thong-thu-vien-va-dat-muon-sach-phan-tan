using System.Net.Http.Json;
using System.Text.Json;
using Grpc.Core;
using Grpc.Net.Client;
using Library.Grpc;
using Microsoft.AspNetCore.SignalR.Client;

if (args.Length > 0 && args[0] == "--grpc-demo")
{
    await RunGrpcDemoAsync(args.Length > 1 ? args[1] : "http://localhost:5101");
    return;
}

var apiBaseUrl = args.Length > 0 ? args[0] : "http://localhost:8000";
var jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web)
{
    PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
};
using var http = new HttpClient
{
    BaseAddress = new Uri(apiBaseUrl),
    Timeout = TimeSpan.FromSeconds(10),
};

try
{
    var health = await http.GetFromJsonAsync<HealthResponse>("/health", jsonOptions)
        ?? throw new InvalidOperationException("API khong tra ve trang thai.");
    Console.WriteLine($"Trang thai API: {health.Status}");

    await SendGraphqlQueryAsync(
        http,
        "Truy van gon cho danh sach sach",
        """
        query {
          books {
            id
            title
            availableCopies
          }
        }
        """,
        jsonOptions);
    await SendGraphqlQueryAsync(
        http,
        "Truy van bang dieu khien cho sach va phieu dat muon",
        """
        query {
          books {
            id
            title
            author
            reservationCount
            reservations {
              id
              status
              createdAt
            }
          }
        }
        """,
        jsonOptions);

    var books = await http.GetFromJsonAsync<List<Book>>("/books", jsonOptions)
        ?? throw new InvalidOperationException("API khong tra ve danh sach sach.");
    Console.WriteLine("Danh sach sach:");
    foreach (var book in books)
    {
        Console.WriteLine($"- {book.Id}: {book.Title} ({book.AvailableCopies} ban co san)");
    }

    if (books.Count == 0)
    {
        Console.WriteLine("Khong co sach de dat muon.");
        return;
    }

    var users = await http.GetFromJsonAsync<List<User>>("/users", jsonOptions)
        ?? throw new InvalidOperationException("API khong tra ve danh sach nguoi dung.");
    if (users.Count == 0)
    {
        Console.WriteLine("Khong co nguoi dung de dat muon.");
        return;
    }

    using var response = await http.PostAsJsonAsync(
        "/reservations",
        new CreateReservationRequest(users[0].Id, books[0].Id),
        jsonOptions);
    response.EnsureSuccessStatusCode();
    var reservation = await response.Content.ReadFromJsonAsync<Reservation>(jsonOptions)
        ?? throw new InvalidOperationException("API khong tra ve phieu dat muon.");

    Console.WriteLine($"Da gui yeu cau dat muon. Ma phieu: {reservation.Id}");
    Console.WriteLine($"Trang thai ban dau: {reservation.Status}");

    await using var connection = new HubConnectionBuilder()
        .WithUrl($"{apiBaseUrl}/hubs/reservations")
        .WithAutomaticReconnect()
        .Build();
    var terminalNotification = new TaskCompletionSource<string>(
        TaskCreationOptions.RunContinuationsAsynchronously);

    connection.On<ReservationStatusMessage>("ReservationStatusChanged", message =>
    {
        Console.WriteLine(
            $"Thong bao SignalR: phieu #{message.ReservationId} -> {message.Status} luc {message.UpdatedAt:HH:mm:ss}");
        if (message.Status is "Reserved" or "Rejected")
        {
            terminalNotification.TrySetResult(message.Status);
        }
    });

    await connection.StartAsync();
    await connection.InvokeAsync("WatchReservation", reservation.Id.ToString());
    Console.WriteLine("Da ket noi SignalR va dang theo doi phieu dat muon.");

    var completed = await Task.WhenAny(
        terminalNotification.Task,
        Task.Delay(TimeSpan.FromSeconds(15)));
    if (completed == terminalNotification.Task)
    {
        Console.WriteLine($"Trang thai cuoi qua SignalR: {terminalNotification.Task.Result}");
    }
    else
    {
        Console.WriteLine("Qua thoi gian cho thong bao trang thai.");
    }

    var latest = await http.GetFromJsonAsync<Reservation>(
        $"/reservations/{reservation.Id}",
        jsonOptions);
    Console.WriteLine($"Trang thai doc lai bang REST: {latest?.Status}");
    Console.WriteLine("Worker se xu ly yeu cau bat dong bo.");
}
catch (HttpRequestException exception)
{
    Console.Error.WriteLine($"Loi giao tiep voi API: {exception.Message}");
    Environment.ExitCode = 1;
}

static async Task SendGraphqlQueryAsync(
    HttpClient http,
    string title,
    string query,
    JsonSerializerOptions jsonOptions)
{
    Console.WriteLine();
    Console.WriteLine(title);
    Console.WriteLine(new string('-', title.Length));
    Console.WriteLine(query);
    var response = await http.PostAsJsonAsync(
        "/graphql",
        new GraphqlRequest(query),
        jsonOptions);
    var body = await response.Content.ReadFromJsonAsync<GraphqlResponse>(jsonOptions);
    if (!response.IsSuccessStatusCode)
    {
        Console.WriteLine(
            $"Loi {(int)response.StatusCode}: {string.Join(", ", body?.Errors ?? [])}");
        return;
    }
    Console.WriteLine(JsonSerializer.Serialize(
        body?.Data,
        new JsonSerializerOptions(jsonOptions) { WriteIndented = true }));
}

static async Task RunGrpcDemoAsync(string serviceAddress)
{
    using var channel = GrpcChannel.ForAddress(serviceAddress);
    var client = new InventoryService.InventoryServiceClient(channel);

    var availability = await client.GetBookAvailabilityAsync(
        new GetBookAvailabilityRequest { BookId = 1 },
        deadline: DateTime.UtcNow.AddSeconds(5));
    Console.WriteLine(
        $"Sach #{availability.BookId}: con {availability.AvailableCopies} ban; kha dung: {availability.Available}");

    await ExpectGrpcErrorAsync(
        "InvalidArgument",
        () => client.GetBookAvailabilityAsync(
            new GetBookAvailabilityRequest { BookId = 0 }).ResponseAsync,
        StatusCode.InvalidArgument);
    await ExpectGrpcErrorAsync(
        "NotFound",
        () => client.GetBookAvailabilityAsync(
            new GetBookAvailabilityRequest { BookId = int.MaxValue }).ResponseAsync,
        StatusCode.NotFound);
    await ExpectGrpcErrorAsync(
        "DeadlineExceeded",
        () => client.GetBookAvailabilityAsync(
            new GetBookAvailabilityRequest { BookId = 1 },
            deadline: DateTime.UtcNow.AddMilliseconds(-1)).ResponseAsync,
        StatusCode.DeadlineExceeded);

    using var cancellation = new CancellationTokenSource();
    cancellation.Cancel();
    await ExpectGrpcErrorAsync(
        "Cancelled",
        () => client.GetBookAvailabilityAsync(
            new GetBookAvailabilityRequest { BookId = 1 },
            cancellationToken: cancellation.Token).ResponseAsync,
        StatusCode.Cancelled);
}

static async Task ExpectGrpcErrorAsync(
    string label,
    Func<Task<GetBookAvailabilityReply>> call,
    StatusCode expectedStatus)
{
    try
    {
        await call();
        throw new InvalidOperationException($"gRPC demo expected {expectedStatus}, but the call succeeded.");
    }
    catch (RpcException exception) when (exception.StatusCode == expectedStatus)
    {
        Console.WriteLine($"{label}: {exception.StatusCode} - {exception.Status.Detail}");
    }
}

internal sealed record HealthResponse(string Status);
internal sealed record Book(int Id, string Title, string Author, string Isbn, int TotalCopies, int AvailableCopies);
internal sealed record User(int Id, string Name, string Email);
internal sealed record CreateReservationRequest(int UserId, int BookId);
internal sealed record Reservation(int Id, int UserId, int BookId, string Status, DateTimeOffset CreatedAt);
internal sealed record ReservationStatusMessage(int ReservationId, string Status, DateTimeOffset UpdatedAt);
internal sealed record GraphqlRequest(string Query);
internal sealed record GraphqlResponse(JsonElement? Data, string[]? Errors);
