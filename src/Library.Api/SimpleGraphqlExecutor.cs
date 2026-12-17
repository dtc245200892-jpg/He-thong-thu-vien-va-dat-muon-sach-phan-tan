using System.Text.RegularExpressions;
using Library.Infrastructure;

namespace Library.Api;

public sealed record GraphqlRequest(string Query);

public sealed record GraphqlResponse(
    Dictionary<string, object?>? Data,
    string[]? Errors)
{
    public bool HasErrors => Errors is { Length: > 0 };
    public static GraphqlResponse FromData(Dictionary<string, object?> data) =>
        new(data, null);
    public static GraphqlResponse FromError(string message) =>
        new(null, [message]);
}

public sealed class SimpleGraphqlExecutor(LibraryRepository repository)
{
    private static readonly string[] SupportedBookFields =
        ["id", "title", "author", "isbn", "totalCopies", "availableCopies", "reservationCount", "reservations"];
    private static readonly string[] SupportedUserFields =
        ["id", "name", "email", "reservationCount", "reservations"];
    private static readonly string[] SupportedReservationFields =
        ["id", "userId", "bookId", "status", "createdAt"];

    public async Task<GraphqlResponse> ExecuteAsync(
        string? query,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return GraphqlResponse.FromError("Truy van GraphQL khong duoc rong.");
        }

        var normalized = Regex.Replace(query, @"\s+", " ").Trim();
        var rootMatch = Regex.Match(
            normalized,
            @"(?:query\s*)?\{\s*(?<root>books|users)\s*\{(?<selection>.*)\}\s*\}",
            RegexOptions.IgnoreCase);
        if (!rootMatch.Success)
        {
            return GraphqlResponse.FromError(
                "Truy van can co dang: query { books { id title } } hoac query { users { id name } }.");
        }

        var root = rootMatch.Groups["root"].Value.ToLowerInvariant();
        var selection = rootMatch.Groups["selection"].Value;
        var requestedFields = ParseSelection(selection);
        if (requestedFields.Count == 0)
        {
            return GraphqlResponse.FromError("Truy van phai yeu cau it nhat mot truong.");
        }

        var supportedFields = root == "books" ? SupportedBookFields : SupportedUserFields;
        var unsupportedFields = requestedFields.Keys
            .Except(supportedFields, StringComparer.Ordinal)
            .ToArray();
        if (unsupportedFields.Length > 0)
        {
            return GraphqlResponse.FromError(
                $"Truong khong ho tro: {string.Join(", ", unsupportedFields)}.");
        }
        if (requestedFields.TryGetValue("reservations", out var reservationsSelection) &&
            reservationsSelection is not null)
        {
            var unsupportedReservationFields = reservationsSelection.Fields.Keys
                .Except(SupportedReservationFields, StringComparer.Ordinal)
                .ToArray();
            if (unsupportedReservationFields.Length > 0)
            {
                return GraphqlResponse.FromError(
                    $"Truong khong ho tro trong reservations: {string.Join(", ", unsupportedReservationFields)}.");
            }
        }

        if (root == "books")
        {
            var books = await repository.ListGraphqlBooksAsync(cancellationToken);
            var result = books.Select(book => ShapeBook(book, requestedFields)).ToArray();
            return GraphqlResponse.FromData(new Dictionary<string, object?> { ["books"] = result });
        }

        var users = await repository.ListGraphqlUsersAsync(cancellationToken);
        var userResult = users.Select(user => ShapeUser(user, requestedFields)).ToArray();
        return GraphqlResponse.FromData(new Dictionary<string, object?> { ["users"] = userResult });
    }

    private static Dictionary<string, Selection?> ParseSelection(string selection)
    {
        var result = new Dictionary<string, Selection?>(StringComparer.Ordinal);
        var position = 0;
        while (position < selection.Length)
        {
            while (position < selection.Length &&
                   (char.IsWhiteSpace(selection[position]) || selection[position] == ','))
            {
                position++;
            }
            if (position >= selection.Length)
            {
                break;
            }

            var start = position;
            while (position < selection.Length &&
                   (char.IsLetterOrDigit(selection[position]) || selection[position] == '_'))
            {
                position++;
            }
            if (start == position)
            {
                position++;
                continue;
            }

            var field = selection[start..position];
            while (position < selection.Length && char.IsWhiteSpace(selection[position]))
            {
                position++;
            }
            if (position < selection.Length && selection[position] == '{')
            {
                var nestedStart = position;
                var depth = 0;
                do
                {
                    if (selection[position] == '{') depth++;
                    if (selection[position] == '}') depth--;
                    position++;
                } while (position < selection.Length && depth > 0);

                var nestedText = selection[(nestedStart + 1)..(position - 1)];
                result[field] = new Selection(ParseSelection(nestedText));
            }
            else
            {
                result[field] = null;
            }
        }
        return result;
    }

    private static Dictionary<string, object?> ShapeBook(
        GraphqlBookRead book,
        IReadOnlyDictionary<string, Selection?> fields)
    {
        var shaped = new Dictionary<string, object?>();
        foreach (var (field, nested) in fields)
        {
            shaped[field] = field switch
            {
                "id" => book.Id,
                "title" => book.Title,
                "author" => book.Author,
                "isbn" => book.Isbn,
                "totalCopies" => book.TotalCopies,
                "availableCopies" => book.AvailableCopies,
                "reservationCount" => book.Reservations.Count,
                "reservations" => nested is null
                    ? book.Reservations
                    : book.Reservations.Select(reservation => ShapeReservation(reservation, nested.Fields)).ToArray(),
                _ => null,
            };
        }
        return shaped;
    }

    private static Dictionary<string, object?> ShapeUser(
        GraphqlUserRead user,
        IReadOnlyDictionary<string, Selection?> fields)
    {
        var shaped = new Dictionary<string, object?>();
        foreach (var (field, nested) in fields)
        {
            shaped[field] = field switch
            {
                "id" => user.Id,
                "name" => user.Name,
                "email" => user.Email,
                "reservationCount" => user.Reservations.Count,
                "reservations" => nested is null
                    ? user.Reservations
                    : user.Reservations.Select(reservation => ShapeReservation(reservation, nested.Fields)).ToArray(),
                _ => null,
            };
        }
        return shaped;
    }

    private static Dictionary<string, object?> ShapeReservation(
        GraphqlReservationRead reservation,
        IReadOnlyDictionary<string, Selection?> fields)
    {
        var shaped = new Dictionary<string, object?>();
        foreach (var (field, _) in fields)
        {
            shaped[field] = field switch
            {
                "id" => reservation.Id,
                "userId" => reservation.UserId,
                "bookId" => reservation.BookId,
                "status" => reservation.Status,
                "createdAt" => reservation.CreatedAt.ToString("O"),
                _ => null,
            };
        }
        return shaped;
    }

    private sealed record Selection(IReadOnlyDictionary<string, Selection?> Fields);
}
