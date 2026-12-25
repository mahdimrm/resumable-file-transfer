using Transfers.Api;
using Transfers.Storage;

var builder = WebApplication.CreateBuilder(args);
var root = builder.Configuration["UploadRoot"] ?? Path.Combine(builder.Environment.ContentRootPath, "uploads");
builder.Services.AddSingleton(new UploadStore(root));

var app = builder.Build();
app.MapUploads();
app.Run();

public partial class Program { }
