using Azure.Core;
using Azure.Identity;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using UpsSync.Clients;
using UpsSync.Infrastructure;
using UpsSync.Storage;
using UpsSync.Sync;

var builder = FunctionsApplication.CreateBuilder(args);

builder.Services
    .AddApplicationInsightsTelemetryWorkerService()
    .ConfigureFunctionsApplicationInsights();

var config = ServiceConfig.FromEnvironment();
builder.Services.AddSingleton(config);

// Managed Identity in Azure, lokal Azure CLI / Visual Studio Code Anmeldung.
builder.Services.AddSingleton<TokenCredential>(_ =>
    Environment.GetEnvironmentVariable("AZURE_FUNCTIONS_ENVIRONMENT") == "Development"
        ? new DefaultAzureCredential()
        : config.ManagedIdentityClientId is { } clientId
            ? new ManagedIdentityCredential(ManagedIdentityId.FromUserAssignedClientId(clientId))
            : new ManagedIdentityCredential(ManagedIdentityId.SystemAssigned));

builder.Services.AddHttpClient("rest", c => c.Timeout = TimeSpan.FromSeconds(100));
builder.Services.AddSingleton(sp => new RestClient(
    sp.GetRequiredService<IHttpClientFactory>().CreateClient("rest"),
    sp.GetRequiredService<TokenCredential>(),
    sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<RestClient>>()));
builder.Services.AddSingleton<GraphClient>();
builder.Services.AddSingleton<SharePointProfileClient>();
builder.Services.AddSingleton<SyncStore>();
builder.Services.AddSingleton<SyncEngine>();

builder.Build().Run();
