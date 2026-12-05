using ReapDeep.Ingestion.Infrastructure;
using ReapDeep.ServiceDefaults;

var builder = WebApplication.CreateSlimBuilder(args);
builder.Configuration.AddSecretFiles();
builder.AddIngestion();

var app = builder.Build();
app.UseIngestion();
app.Run();
