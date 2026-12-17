using Npgsql;

namespace Library.Infrastructure;

public sealed class LibraryRepository(NpgsqlDataSource dataSource)
{
    public async Task<IReadOnlyList<GraphqlBookRead>> ListGraphqlBooksAsync(
        CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            """
            SELECT b.id, b.title, b.author, b.isbn, b.total_copies, b.available_copies,
                   r.id, r.user_id, r.status, r.created_at
            FROM books b
            LEFT JOIN reservations r ON r.book_id = b.id
            ORDER BY b.id, r.id
            """,
            connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var books = new Dictionary<int, (BookRead Book, List<GraphqlReservationRead> Reservations)>();
        while (await reader.ReadAsync(cancellationToken))
        {
            var id = reader.GetInt32(0);
            if (!books.TryGetValue(id, out var item))
            {
                item = (
                    new BookRead(id, reader.GetString(1), reader.GetString(2), reader.GetString(3),
                        reader.GetInt32(4), reader.GetInt32(5)),
                    []);
                books[id] = item;
            }
            if (!await reader.IsDBNullAsync(6, cancellationToken))
            {
                item.Reservations.Add(new GraphqlReservationRead(
                    reader.GetInt32(6),
                    reader.GetInt32(7),
                    id,
                    reader.GetString(8),
                    reader.GetFieldValue<DateTimeOffset>(9)));
            }
        }
        return books.Values
            .Select(item => new GraphqlBookRead(
                item.Book.Id,
                item.Book.Title,
                item.Book.Author,
                item.Book.Isbn,
                item.Book.TotalCopies,
                item.Book.AvailableCopies,
                item.Reservations))
            .ToArray();
    }

    public async Task<IReadOnlyList<GraphqlUserRead>> ListGraphqlUsersAsync(
        CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            """
            SELECT u.id, u.name, u.email,
                   r.id, r.book_id, r.status, r.created_at
            FROM users u
            LEFT JOIN reservations r ON r.user_id = u.id
            ORDER BY u.id, r.id
            """,
            connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var users = new Dictionary<int, (UserRead User, List<GraphqlReservationRead> Reservations)>();
        while (await reader.ReadAsync(cancellationToken))
        {
            var id = reader.GetInt32(0);
            if (!users.TryGetValue(id, out var item))
            {
                item = (new UserRead(id, reader.GetString(1), reader.GetString(2)), []);
                users[id] = item;
            }
            if (!await reader.IsDBNullAsync(3, cancellationToken))
            {
                item.Reservations.Add(new GraphqlReservationRead(
                    reader.GetInt32(3),
                    id,
                    reader.GetInt32(4),
                    reader.GetString(5),
                    reader.GetFieldValue<DateTimeOffset>(6)));
            }
        }
        return users.Values
            .Select(item => new GraphqlUserRead(
                item.User.Id,
                item.User.Name,
                item.User.Email,
                item.Reservations))
            .ToArray();
    }
    public async Task<IReadOnlyList<BookRead>> ListBooksAsync(
        string? query,
        int offset,
        int limit,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            """
            SELECT id, title, author, isbn, total_copies, available_copies
            FROM books
            WHERE @query = '' OR title ILIKE @pattern OR author ILIKE @pattern OR isbn ILIKE @pattern
            ORDER BY id
            OFFSET @offset LIMIT @limit
            """,
            connection);
        command.Parameters.AddWithValue("query", query ?? "");
        command.Parameters.AddWithValue("pattern", $"%{query ?? ""}%");
        command.Parameters.AddWithValue("offset", offset);
        command.Parameters.AddWithValue("limit", limit);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var books = new List<BookRead>();
        while (await reader.ReadAsync(cancellationToken))
        {
            books.Add(ReadBook(reader));
        }
        return books;
    }

    public async Task<BookRead?> GetBookAsync(int id, CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            """
            SELECT id, title, author, isbn, total_copies, available_copies
            FROM books WHERE id = @id
            """,
            connection);
        command.Parameters.AddWithValue("id", id);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadBook(reader) : null;
    }

    public async Task<BookRead> CreateBookAsync(BookCreate book, CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO books (title, author, isbn, total_copies, available_copies)
            VALUES (@title, @author, @isbn, @total, @total)
            RETURNING id, title, author, isbn, total_copies, available_copies
            """,
            connection);
        command.Parameters.AddWithValue("title", book.Title);
        command.Parameters.AddWithValue("author", book.Author);
        command.Parameters.AddWithValue("isbn", book.Isbn);
        command.Parameters.AddWithValue("total", book.TotalCopies);
        try
        {
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            await reader.ReadAsync(cancellationToken);
            return ReadBook(reader);
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            throw new DuplicateResourceException("ISBN da ton tai", exception);
        }
    }

    public async Task<IReadOnlyList<UserRead>> ListUsersAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            "SELECT id, name, email FROM users ORDER BY id",
            connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var users = new List<UserRead>();
        while (await reader.ReadAsync(cancellationToken))
        {
            users.Add(new UserRead(reader.GetInt32(0), reader.GetString(1), reader.GetString(2)));
        }
        return users;
    }

    public async Task<UserRead> CreateUserAsync(UserCreate user, CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            "INSERT INTO users (name, email) VALUES (@name, @email) RETURNING id, name, email",
            connection);
        command.Parameters.AddWithValue("name", user.Name);
        command.Parameters.AddWithValue("email", user.Email);
        try
        {
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            await reader.ReadAsync(cancellationToken);
            return new UserRead(reader.GetInt32(0), reader.GetString(1), reader.GetString(2));
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            throw new DuplicateResourceException("Email da duoc su dung", exception);
        }
    }

    public async Task<ReservationRead> CreateReservationAsync(
        ReservationCreate request,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        if (!await ExistsAsync(connection, transaction, "users", request.UserId, cancellationToken))
        {
            throw new ResourceNotFoundException("Khong tim thay nguoi dung");
        }
        if (!await ExistsAsync(connection, transaction, "books", request.BookId, cancellationToken))
        {
            throw new ResourceNotFoundException("Khong tim thay sach");
        }

        await using var command = new NpgsqlCommand(
            """
            INSERT INTO reservations (user_id, book_id, status)
            VALUES (@user_id, @book_id, 'Pending')
            RETURNING id, user_id, book_id, status, created_at
            """,
            connection,
            transaction);
        command.Parameters.AddWithValue("user_id", request.UserId);
        command.Parameters.AddWithValue("book_id", request.BookId);
        ReservationRead result;
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            await reader.ReadAsync(cancellationToken);
            result = ReadReservation(reader);
        }

        await using var outbox = new NpgsqlCommand(
            "INSERT INTO outbox_events (reservation_id) VALUES (@reservation_id)",
            connection,
            transaction);
        outbox.Parameters.AddWithValue("reservation_id", result.Id);
        await outbox.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return result;
    }

    public async Task<ReservationRead?> GetReservationAsync(int id, CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            """
            SELECT id, user_id, book_id, status, created_at
            FROM reservations WHERE id = @id
            """,
            connection);
        command.Parameters.AddWithValue("id", id);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadReservation(reader) : null;
    }

    public async Task<IReadOnlyList<ReservationRead>> ListUserReservationsAsync(
        int userId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        if (!await ExistsAsync(connection, null, "users", userId, cancellationToken))
        {
            throw new ResourceNotFoundException("Khong tim thay nguoi dung");
        }
        await using var command = new NpgsqlCommand(
            """
            SELECT id, user_id, book_id, status, created_at
            FROM reservations WHERE user_id = @user_id ORDER BY created_at DESC
            """,
            connection);
        command.Parameters.AddWithValue("user_id", userId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var reservations = new List<ReservationRead>();
        while (await reader.ReadAsync(cancellationToken))
        {
            reservations.Add(ReadReservation(reader));
        }
        return reservations;
    }

    public async Task<ReservationRead> BorrowReservationAsync(
        int reservationId,
        CancellationToken cancellationToken = default)
    {
        return await ChangeReservationStatusAsync(reservationId, "Reserved", "Borrowed", false, cancellationToken);
    }

    public async Task<ReservationRead> ReturnReservationAsync(
        int reservationId,
        CancellationToken cancellationToken = default)
    {
        return await ChangeReservationStatusAsync(reservationId, "Borrowed", "Returned", true, cancellationToken);
    }

    public Task<ReservationRead> UpdateReservationStatusAsync(
        int reservationId,
        string status,
        CancellationToken cancellationToken = default) =>
        status switch
        {
            "Borrowed" => BorrowReservationAsync(reservationId, cancellationToken),
            "Returned" => ReturnReservationAsync(reservationId, cancellationToken),
            _ => throw new ArgumentOutOfRangeException(nameof(status), "Trang thai cap nhat khong duoc ho tro"),
        };

    public async Task<string> ProcessReservationAsync(int reservationId, CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var reservation = await LockReservationAsync(connection, transaction, reservationId, cancellationToken);
        if (reservation is null)
        {
            throw new ResourceNotFoundException("Khong tim thay yeu cau dat muon");
        }
        if (reservation.Status != "Pending")
        {
            await transaction.CommitAsync(cancellationToken);
            return reservation.Status;
        }

        await using var book = new NpgsqlCommand(
            "SELECT available_copies FROM books WHERE id = @id FOR UPDATE",
            connection,
            transaction);
        book.Parameters.AddWithValue("id", reservation.BookId);
        var available = await book.ExecuteScalarAsync(cancellationToken);
        var nextStatus = available is int copies && copies > 0 ? "Reserved" : "Rejected";
        if (nextStatus == "Reserved")
        {
            await using var decrement = new NpgsqlCommand(
                "UPDATE books SET available_copies = available_copies - 1 WHERE id = @id",
                connection,
                transaction);
            decrement.Parameters.AddWithValue("id", reservation.BookId);
            await decrement.ExecuteNonQueryAsync(cancellationToken);
        }
        await using var update = new NpgsqlCommand(
            "UPDATE reservations SET status = @status WHERE id = @id",
            connection,
            transaction);
        update.Parameters.AddWithValue("status", nextStatus);
        update.Parameters.AddWithValue("id", reservationId);
        await update.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return nextStatus;
    }

    public async Task<IReadOnlyList<OutboxMessage>> GetPendingOutboxMessagesAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        CancellationToken cancellationToken = default)
    {
        await using var command = new NpgsqlCommand(
            """
            SELECT id, reservation_id FROM outbox_events
            WHERE dispatched = false ORDER BY id LIMIT 50
            FOR UPDATE SKIP LOCKED
            """,
            connection,
            transaction);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var messages = new List<OutboxMessage>();
        while (await reader.ReadAsync(cancellationToken))
        {
            messages.Add(new OutboxMessage(reader.GetInt64(0), reader.GetInt32(1)));
        }
        return messages;
    }

    public async Task MarkOutboxDispatchedAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        long id,
        CancellationToken cancellationToken = default)
    {
        await using var command = new NpgsqlCommand(
            "UPDATE outbox_events SET dispatched = true WHERE id = @id",
            connection,
            transaction);
        command.Parameters.AddWithValue("id", id);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private async Task<ReservationRead> ChangeReservationStatusAsync(
        int reservationId,
        string currentStatus,
        string nextStatus,
        bool restoreCopy,
        CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var reservation = await LockReservationAsync(connection, transaction, reservationId, cancellationToken);
        if (reservation is null)
        {
            throw new ResourceNotFoundException("Khong tim thay yeu cau dat muon");
        }
        if (reservation.Status != currentStatus)
        {
            throw new InvalidReservationTransitionException();
        }

        if (restoreCopy)
        {
            await using var bookLock = new NpgsqlCommand(
                "SELECT id FROM books WHERE id = @id FOR UPDATE",
                connection,
                transaction);
            bookLock.Parameters.AddWithValue("id", reservation.BookId);
            if (await bookLock.ExecuteScalarAsync(cancellationToken) is null)
            {
                throw new ResourceNotFoundException("Khong tim thay sach");
            }
            await using var restore = new NpgsqlCommand(
                "UPDATE books SET available_copies = available_copies + 1 WHERE id = @id",
                connection,
                transaction);
            restore.Parameters.AddWithValue("id", reservation.BookId);
            await restore.ExecuteNonQueryAsync(cancellationToken);
        }

        await using var update = new NpgsqlCommand(
            "UPDATE reservations SET status = @status WHERE id = @id",
            connection,
            transaction);
        update.Parameters.AddWithValue("status", nextStatus);
        update.Parameters.AddWithValue("id", reservationId);
        await update.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return reservation with { Status = nextStatus };
    }

    private static async Task<ReservationRead?> LockReservationAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        int id,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            """
            SELECT id, user_id, book_id, status, created_at
            FROM reservations WHERE id = @id FOR UPDATE
            """,
            connection,
            transaction);
        command.Parameters.AddWithValue("id", id);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadReservation(reader) : null;
    }

    private static async Task<bool> ExistsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        string table,
        int id,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand($"SELECT EXISTS (SELECT 1 FROM {table} WHERE id = @id)", connection, transaction);
        command.Parameters.AddWithValue("id", id);
        return (bool)(await command.ExecuteScalarAsync(cancellationToken) ?? false);
    }

    private static BookRead ReadBook(NpgsqlDataReader reader) =>
        new(reader.GetInt32(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetInt32(4), reader.GetInt32(5));

    private static ReservationRead ReadReservation(NpgsqlDataReader reader) =>
        new(reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(2), reader.GetString(3), reader.GetFieldValue<DateTimeOffset>(4));
}
