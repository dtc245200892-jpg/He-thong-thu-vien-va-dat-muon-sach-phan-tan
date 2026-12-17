using Library.Infrastructure;
using Microsoft.AspNetCore.Server.Kestrel.Core;

var builder = WebApplication.CreateBuilder(args);
var grpcPort = builder.Configuration.GetValue("Grpc:Port", 5101);
builder.WebHost.ConfigureKestrel(options =>
{
    options.ListenAnyIP(grpcPort, endpoint => endpoint.Protocols = HttpProtocols.Http2);
});

var dataSource = LibraryDatabase.CreateDataSource();
builder.Services.AddSingleton(dataSource);
builder.Services.AddSingleton<LibraryRepository>();
builder.Services.AddGrpc();

var app = builder.Build();
await LibraryDatabase.InitializeAsync(dataSource);
app.MapGrpcService<InventoryGrpcService>();
app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
app.Run();
