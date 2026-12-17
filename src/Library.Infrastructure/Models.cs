namespace Library.Infrastructure;

public sealed record BookRead(
    int Id,
    string Title,
    string Author,
    string Isbn,
    int TotalCopies,
    int AvailableCopies);

public sealed record BookCreate(
    string Title,
    string Author,
    string Isbn,
    int TotalCopies = 1);

public sealed record UserRead(int Id, string Name, string Email);

public sealed record UserCreate(string Name, string Email);

public sealed record ReservationCreate(int UserId, int BookId);

public sealed record ReservationStatusUpdate(string Status);

public sealed record ReservationRead(
    int Id,
    int UserId,
    int BookId,
    string Status,
    DateTimeOffset CreatedAt);

public sealed record BookAvailability(int BookId, bool Available, int AvailableCopies);

public sealed record OutboxMessage(long Id, int ReservationId);

public sealed record GraphqlReservationRead(
    int Id,
    int UserId,
    int BookId,
    string Status,
    DateTimeOffset CreatedAt);

public sealed record GraphqlBookRead(
    int Id,
    string Title,
    string Author,
    string Isbn,
    int TotalCopies,
    int AvailableCopies,
    IReadOnlyList<GraphqlReservationRead> Reservations);

public sealed record GraphqlUserRead(
    int Id,
    string Name,
    string Email,
    IReadOnlyList<GraphqlReservationRead> Reservations);

public sealed record ReservationStatusMessage(
    int ReservationId,
    string Status,
    DateTimeOffset UpdatedAt);

public sealed class ResourceNotFoundException(string message) : Exception(message)
{
}

public sealed class InvalidReservationTransitionException : Exception
{
}

public sealed class DuplicateResourceException(string message, Exception? inner = null)
    : Exception(message, inner);
