using ReapDeep.QueryApi.Infrastructure;
using ReapDeep.ServiceDefaults;

var builder = WebApplication.CreateSlimBuilder(args);
builder.Configuration.AddSecretFiles();
builder.AddQueryApi();

var app = builder.Build();
app.UseQueryApi();
app.Run();
