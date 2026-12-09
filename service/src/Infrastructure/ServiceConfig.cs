namespace UpsSync.Infrastructure;

/// <summary>Konfiguration aus den App-Settings der Function App.</summary>
public sealed class ServiceConfig
{
    public string TenantId { get; init; } = "";
    /// <summary>z. B. https://contoso-admin.sharepoint.com</summary>
    public string SpoAdminUrl { get; init; } = "";
    /// <summary>Storage-Account-Name (Zugriff nur über Managed Identity).</summary>
    public string StorageAccountName { get; init; } = "";
    /// <summary>Client-ID einer user-assigned Identity; leer = system-assigned.</summary>
    public string? ManagedIdentityClientId { get; init; }
    /// <summary>Objekt-ID der App-Registrierung, auf der Verzeichniserweiterungen angelegt werden.</summary>
    public string ExtensionAppObjectId { get; init; } = "";
    /// <summary>App-ID (Client-ID) derselben App-Registrierung.</summary>
    public string ExtensionAppId { get; init; } = "";
    public string AdminRole { get; init; } = "UpsSync.Admin";
    public bool AuthDisabledForLocalDev { get; init; }
    public string QueueName { get; init; } = "ups-sync-runs";

    public static ServiceConfig FromEnvironment()
    {
        string Get(string key, string fallback = "") => Environment.GetEnvironmentVariable(key) ?? fallback;
        var isDev = string.Equals(Get("AZURE_FUNCTIONS_ENVIRONMENT"), "Development", StringComparison.OrdinalIgnoreCase);
        return new ServiceConfig
        {
            TenantId = Get("UPSSYNC_TENANT_ID"),
            SpoAdminUrl = Get("UPSSYNC_SPO_ADMIN_URL").TrimEnd('/'),
            StorageAccountName = Get("UPSSYNC_STORAGE_ACCOUNT", Get("AzureWebJobsStorage__accountName")),
            ManagedIdentityClientId = string.IsNullOrWhiteSpace(Get("UPSSYNC_MI_CLIENT_ID")) ? null : Get("UPSSYNC_MI_CLIENT_ID"),
            ExtensionAppObjectId = Get("UPSSYNC_EXTENSION_APP_OBJECT_ID"),
            ExtensionAppId = Get("UPSSYNC_EXTENSION_APP_ID"),
            AdminRole = Get("UPSSYNC_ADMIN_ROLE", "UpsSync.Admin"),
            // Nur lokal: Authentifizierung überspringen. In Azure wird das Flag ignoriert.
            AuthDisabledForLocalDev = isDev && string.Equals(Get("UPSSYNC_AUTH_DISABLED"), "true", StringComparison.OrdinalIgnoreCase)
        };
    }

    public string SpoResource
    {
        get
        {
            var uri = new Uri(SpoAdminUrl);
            return $"{uri.Scheme}://{uri.Host}";
        }
    }
}
