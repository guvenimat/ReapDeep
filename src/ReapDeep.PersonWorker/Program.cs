using ReapDeep.PersonWorker.Identity;
using ReapDeep.PersonWorker.Infrastructure;
using ReapDeep.ServiceDefaults;

if (PersonResync.TryParseArgs(args, out var projectId))
{
    var configuration = Host.CreateApplicationBuilder().Configuration;
    configuration.AddSecretFiles();
    return await PersonResync.RunAsync(configuration.GetConnectionString("Postgres"), projectId);
}

var builder = Host.CreateApplicationBuilder(args);
builder.Configuration.AddSecretFiles();
builder.AddPersonWorker();
builder.Build().Run();
return 0;
