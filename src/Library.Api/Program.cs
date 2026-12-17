using System.Net.Mail;
using System.Text.Json;
using Grpc.Core;
using Library.Grpc;
using Microsoft.AspNetCore.SignalR;
using Library.Api;
using Library.Infrastructure;

var builder = WebApplication.CreateBuilder(args);
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
});

var dataSource = LibraryDatabase.CreateDataSource();
builder.Services.AddSingleton(dataSource);
builder.Services.AddSingleton<LibraryRepository>();
builder.Services.AddGrpcClient<InventoryService.InventoryServiceClient>(options =>
{
    var address = builder.Configuration["Grpc:InventoryAddress"] ?? "http://localhost:5101";
    options.Address = new Uri(address);
});
builder.Services.AddSignalR();
builder.Services.AddSingleton<SimpleGraphqlExecutor>();

var app = builder.Build();
app.UseDefaultFiles();
app.UseStaticFiles();

await LibraryDatabase.InitializeAsync(dataSource);

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

app.MapPost("/graphql", async (
    GraphqlRequest request,
    SimpleGraphqlExecutor executor,
    CancellationToken cancellationToken) =>
{
    var response = await executor.ExecuteAsync(request.Query, cancellationToken);
    return response.HasErrors
        ? Results.BadRequest(response)
        : Results.Ok(response);
});

app.MapGet("/books", async (
    string? q,
    int? offset,
    int? limit,
    LibraryRepository repository,
    CancellationToken cancellationToken) =>
{
    var actualOffset = offset ?? 0;
    var actualLimit = limit ?? 20;
    if (actualOffset < 0 || actualLimit is < 1 or > 100)
    {
        return ApiResponses.Problem(
            StatusCodes.Status400BadRequest,
            "Invalid pagination",
            "offset phai >= 0 va limit phai trong khoang 1-100");
    }
    return Results.Ok(await repository.ListBooksAsync(q, actualOffset, actualLimit, cancellationToken));
});

app.MapPost("/books", async (
    BookCreate request,
    LibraryRepository repository,
    CancellationToken cancellationToken) =>
{
    var errors = new Dictionary<string, string[]>();
    if (string.IsNullOrWhiteSpace(request.Title) || request.Title.Trim().Length > 255)
    {
        errors["title"] = ["title is required and must be at most 255 characters"];
    }
    if (string.IsNullOrWhiteSpace(request.Author) || request.Author.Trim().Length > 160)
    {
        errors["author"] = ["author is required and must be at most 160 characters"];
    }
    if (string.IsNullOrWhiteSpace(request.Isbn) || request.Isbn.Trim().Length > 32)
    {
        errors["isbn"] = ["isbn is required and must be at most 32 characters"];
    }
    if (request.TotalCopies < 0)
    {
        errors["total_copies"] = ["total_copies must be zero or greater"];
    }
    if (errors.Count > 0)
    {
        return ApiResponses.ValidationProblem(errors);
    }

    try
    {
        var book = await repository.CreateBookAsync(
            request with
            {
                Title = request.Title.Trim(),
                Author = request.Author.Trim(),
                Isbn = request.Isbn.Trim(),
            },
            cancellationToken);
        return Results.Created($"/books/{book.Id}", book);
    }
    catch (DuplicateResourceException exception)
    {
        return ApiResponses.Problem(StatusCodes.Status409Conflict, "Conflict", exception.Message);
    }
});

app.MapGet("/books/{bookId:int}", async (
    int bookId,
    LibraryRepository repository,
    CancellationToken cancellationToken) =>
{
    var book = await repository.GetBookAsync(bookId, cancellationToken);
    return book is null
        ? ApiResponses.Problem(StatusCodes.Status404NotFound, "Not Found", "Khong tim thay sach")
        : Results.Ok(book);
});

app.MapGet("/books/{bookId:int}/availability", async (
    int bookId,
    InventoryService.InventoryServiceClient grpcClient,
    CancellationToken cancellationToken) =>
{
    try
    {
        var reply = await grpcClient.GetBookAvailabilityAsync(
            new GetBookAvailabilityRequest { BookId = bookId },
            deadline: DateTime.UtcNow.AddSeconds(5),
            cancellationToken: cancellationToken);
        return Results.Ok(new BookAvailability(
            reply.BookId,
            reply.Available,
            reply.AvailableCopies));
    }
    catch (RpcException exception) when (exception.StatusCode == StatusCode.InvalidArgument)
    {
        return ApiResponses.Problem(
            StatusCodes.Status400BadRequest,
            "Invalid book ID",
            exception.Status.Detail);
    }
    catch (RpcException exception) when (exception.StatusCode == StatusCode.NotFound)
    {
        return ApiResponses.Problem(
            StatusCodes.Status404NotFound,
            "Not Found",
            exception.Status.Detail);
    }
    catch (RpcException exception) when (exception.StatusCode == StatusCode.DeadlineExceeded)
    {
        return ApiResponses.Problem(
            StatusCodes.Status504GatewayTimeout,
            "Inventory service timeout",
            "Dich vu kiem tra ton kho khong phan hoi trong thoi gian cho phep");
    }
    catch (RpcException exception) when (exception.StatusCode == StatusCode.Unavailable)
    {
        app.Logger.LogError(exception, "Inventory gRPC service is unavailable");
        return ApiResponses.Problem(
            StatusCodes.Status503ServiceUnavailable,
            "Inventory service unavailable",
            "Dich vu kiem tra ton kho tam thoi khong kha dung");
    }
    catch (RpcException exception) when (exception.StatusCode != StatusCode.Cancelled)
    {
        app.Logger.LogError(exception, "Inventory gRPC request failed with {StatusCode}", exception.StatusCode);
        return ApiResponses.Problem(
            StatusCodes.Status502BadGateway,
            "Inventory service error",
            "Dich vu kiem tra ton kho khong the xu ly yeu cau");
    }
});

app.MapGet("/users", async (LibraryRepository repository, CancellationToken cancellationToken) =>
    Results.Ok(await repository.ListUsersAsync(cancellationToken)));

app.MapPost("/users", async (
    UserCreate request,
    LibraryRepository repository,
    CancellationToken cancellationToken) =>
{
    var name = request.Name?.Trim() ?? "";
    var email = request.Email?.Trim() ?? "";
    var errors = new Dictionary<string, string[]>();
    if (string.IsNullOrWhiteSpace(name) || name.Length > 120)
    {
        errors["name"] = ["name is required and must be at most 120 characters"];
    }
    if (string.IsNullOrWhiteSpace(email) || email.Length > 255)
    {
        errors["email"] = ["email is required and must be at most 255 characters"];
    }
    else
    {
        try
        {
            var parsedEmail = new MailAddress(email);
            if (!string.Equals(parsedEmail.Address, email, StringComparison.OrdinalIgnoreCase))
            {
                errors["email"] = ["email must be a valid email address"];
            }
        }
        catch (FormatException)
        {
            errors["email"] = ["email must be a valid email address"];
        }
    }
    if (errors.Count > 0)
    {
        return ApiResponses.ValidationProblem(errors);
    }

    try
    {
        var user = await repository.CreateUserAsync(new UserCreate(name, email), cancellationToken);
        return Results.Created($"/users/{user.Id}", user);
    }
    catch (DuplicateResourceException exception)
    {
        return ApiResponses.Problem(StatusCodes.Status409Conflict, "Conflict", exception.Message);
    }
});

app.MapPost("/reservations", async (
    ReservationCreate request,
    LibraryRepository repository,
    CancellationToken cancellationToken) =>
{
    if (request.UserId <= 0 || request.BookId <= 0)
    {
        return ApiResponses.ValidationProblem(
            new Dictionary<string, string[]>
            {
                ["user_id"] = request.UserId <= 0 ? ["user_id must be greater than zero"] : [],
                ["book_id"] = request.BookId <= 0 ? ["book_id must be greater than zero"] : [],
            }
            .Where(item => item.Value.Length > 0)
            .ToDictionary(item => item.Key, item => item.Value));
    }
    try
    {
        var reservation = await repository.CreateReservationAsync(request, cancellationToken);
        return Results.Accepted($"/reservations/{reservation.Id}", reservation);
    }
    catch (ResourceNotFoundException exception)
    {
        return ApiResponses.Problem(StatusCodes.Status404NotFound, "Not Found", exception.Message);
    }
});

app.MapPost("/internal/reservations/{reservationId:int}/status", async (
    int reservationId,
    ReservationStatusMessage message,
    IHubContext<LibraryReservationHub> hubContext,
    CancellationToken cancellationToken) =>
{
    if (reservationId != message.ReservationId)
    {
        return ApiResponses.Problem(
            StatusCodes.Status400BadRequest,
            "Invalid status notification",
            "Ma phieu trong duong dan va noi dung khong khop");
    }

    await hubContext.Clients
        .Group(LibraryReservationGroups.ForReservation(reservationId))
        .SendAsync("ReservationStatusChanged", message, cancellationToken);
    return Results.Ok(message);
});

app.MapGet("/reservations/{reservationId:int}", async (
    int reservationId,
    LibraryRepository repository,
    CancellationToken cancellationToken) =>
{
    var reservation = await repository.GetReservationAsync(reservationId, cancellationToken);
    return reservation is null
        ? ApiResponses.Problem(StatusCodes.Status404NotFound, "Not Found", "Khong tim thay yeu cau dat muon")
        : Results.Ok(reservation);
});

app.MapGet("/users/{userId:int}/reservations", async (
    int userId,
    LibraryRepository repository,
    CancellationToken cancellationToken) =>
{
    try
    {
        return Results.Ok(await repository.ListUserReservationsAsync(userId, cancellationToken));
    }
    catch (ResourceNotFoundException exception)
    {
        return ApiResponses.Problem(StatusCodes.Status404NotFound, "Not Found", exception.Message);
    }
});

app.MapPatch("/reservations/{reservationId:int}", async (
    int reservationId,
    ReservationStatusUpdate request,
    LibraryRepository repository,
    IHubContext<LibraryReservationHub> hubContext,
    CancellationToken cancellationToken) =>
{
    if (request.Status is not ("Borrowed" or "Returned"))
    {
        return ApiResponses.ValidationProblem(
            new Dictionary<string, string[]>
            {
                ["status"] = ["status must be either 'Borrowed' or 'Returned'"],
            });
    }

    try
    {
        var reservation = await repository.UpdateReservationStatusAsync(
            reservationId,
            request.Status,
            cancellationToken);
        await hubContext.Clients
            .Group(LibraryReservationGroups.ForReservation(reservationId))
            .SendAsync(
                "ReservationStatusChanged",
                new ReservationStatusMessage(
                    reservation.Id,
                    reservation.Status,
                    DateTimeOffset.UtcNow),
                cancellationToken);
        return Results.Ok(reservation);
    }
    catch (ResourceNotFoundException exception)
    {
        return ApiResponses.Problem(StatusCodes.Status404NotFound, "Not Found", exception.Message);
    }
    catch (InvalidReservationTransitionException)
    {
        return ApiResponses.Problem(
            StatusCodes.Status409Conflict,
            "Conflict",
            "Trang thai hien tai khong cho phep thao tac nay");
    }
});

app.MapHub<LibraryReservationHub>("/hubs/reservations");

app.Run();

public sealed class LibraryReservationHub : Hub
{
    public Task WatchReservation(string reservationId) =>
        Groups.AddToGroupAsync(
            Context.ConnectionId,
            LibraryReservationGroups.ForReservation(reservationId));
}

public static class LibraryReservationGroups
{
    public static string ForReservation(int reservationId) =>
        $"reservation:{reservationId}";

    public static string ForReservation(string reservationId) =>
        $"reservation:{reservationId}";
}
