using ReapDeep.Recommender.Infrastructure;
using ReapDeep.ServiceDefaults;

var builder = WebApplication.CreateSlimBuilder(args);
builder.Configuration.AddSecretFiles();
builder.AddRecommender();

var app = builder.Build();
app.UseRecommender();
app.Run();
