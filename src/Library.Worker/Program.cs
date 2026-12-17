using Library.Infrastructure;
using Library.Worker;

using var dataSource = LibraryDatabase.CreateDataSource();
await LibraryDatabase.InitializeAsync(dataSource);

using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    cancellation.Cancel();
};

var repository = new LibraryRepository(dataSource);
var worker = new ReservationWorker(dataSource, repository);
await worker.RunAsync(cancellation.Token);
