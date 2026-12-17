using Grpc.Core;
using Library.Grpc;
using Library.Infrastructure;

public sealed class InventoryGrpcService(LibraryRepository repository)
    : InventoryService.InventoryServiceBase
{
    public override async Task<GetBookAvailabilityReply> GetBookAvailability(
        GetBookAvailabilityRequest request,
        ServerCallContext context)
    {
        if (request.BookId <= 0)
        {
            throw new RpcException(new Status(
                StatusCode.InvalidArgument,
                "book_id must be greater than zero"));
        }

        var book = await repository.GetBookAsync(request.BookId, context.CancellationToken);
        if (book is null)
        {
            throw new RpcException(new Status(StatusCode.NotFound, "Khong tim thay sach"));
        }

        return new GetBookAvailabilityReply
        {
            BookId = book.Id,
            Available = book.AvailableCopies > 0,
            AvailableCopies = book.AvailableCopies,
        };
    }
}
