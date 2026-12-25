using Transfers.Api;
using Transfers.Storage;
using Transfers.Tus;

var builder = WebApplication.CreateBuilder(args);
var root = builder.Configuration["UploadRoot"] ?? Path.Combine(builder.Environment.ContentRootPath, "uploads");
builder.Services.AddSingleton(new UploadStore(root));

var app = builder.Build();
app.UseDefaultFiles();
app.UseStaticFiles();
app.MapVideoIngest(root);
app.MapUploads();
app.Run();

public partial class Program { }
