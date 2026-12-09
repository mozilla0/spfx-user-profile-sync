// Entra UPS Sync – Azure-Ressourcen und Entra-Objekte in einem Durchgang.
// Bereitstellung: scripts/Deploy-UpsSync.ps1 oder
//   az deployment group create -g <rg> -f infra/main.bicep -p tenantName=<contoso>
// Benötigt: Owner auf der Ressourcengruppe und die Entra-Rolle «Privileged Role Administrator»
// (oder «Global Administrator»), damit die Managed Identity Graph-Berechtigungen erhalten kann.

extension microsoftGraphV1

@description('SharePoint-Mandantenname, z. B. "contoso" für contoso.sharepoint.com')
param tenantName string

@description('Azure-Region')
param location string = resourceGroup().location

@description('Kurzes Präfix für die Ressourcennamen (nur Kleinbuchstaben und Ziffern)')
@maxLength(10)
param prefix string = 'upssync'

@description('Anzeigename der App-Registrierung (muss mit webApiPermissionRequests im SPFx-Paket übereinstimmen)')
param apiAppDisplayName string = 'Entra UPS Sync API'

@description('Optional: Objekt-ID der Entra-Gruppe, die die Rolle UpsSync.Admin erhält')
param adminGroupObjectId string = ''

@description('Optional: E-Mail-Adresse für Warnungen bei fehlgeschlagenen Läufen')
param alertEmail string = ''

@description('Maximale Anzahl Instanzen (Flex Consumption)')
param maximumInstanceCount int = 10

var suffix = uniqueString(resourceGroup().id, prefix)
var tenantId = tenant().tenantId
var spoRootUrl = 'https://${tenantName}.sharepoint.com'
var spoAdminUrl = 'https://${tenantName}-admin.sharepoint.com'
var storageName = take('st${prefix}${suffix}', 24)
var functionAppName = 'func-${prefix}-${suffix}'
var deploymentContainer = 'deploymentpackage'
var identifierUri = 'api://${tenantId}/ups-sync-${suffix}'
var adminRoleValue = 'UpsSync.Admin'
var adminRoleId = guid(resourceGroup().id, 'UpsSync.Admin')
var scopeId = guid(resourceGroup().id, 'user_impersonation')

// ---------------------------------------------------------------- Monitoring
resource logs 'Microsoft.OperationalInsights/workspaces@2023-09-01' = {
  name: 'log-${prefix}-${suffix}'
  location: location
  properties: {
    sku: { name: 'PerGB2018' }
    retentionInDays: 30
  }
}

resource insights 'Microsoft.Insights/components@2020-02-02' = {
  name: 'appi-${prefix}-${suffix}'
  location: location
  kind: 'web'
  properties: {
    Application_Type: 'web'
    WorkspaceResourceId: logs.id
    DisableLocalAuth: true
  }
}

// ---------------------------------------------------------------- Storage (nur Entra-Zugriff)
resource storage 'Microsoft.Storage/storageAccounts@2023-05-01' = {
  name: storageName
  location: location
  kind: 'StorageV2'
  sku: { name: 'Standard_LRS' }
  properties: {
    allowSharedKeyAccess: false
    allowBlobPublicAccess: false
    minimumTlsVersion: 'TLS1_2'
    supportsHttpsTrafficOnly: true
    defaultToOAuthAuthentication: true
  }
}

resource blobService 'Microsoft.Storage/storageAccounts/blobServices@2023-05-01' = {
  parent: storage
  name: 'default'
}

resource container 'Microsoft.Storage/storageAccounts/blobServices/containers@2023-05-01' = {
  parent: blobService
  name: deploymentContainer
}

// ---------------------------------------------------------------- Function App (Flex Consumption, .NET 10 isolated)
resource plan 'Microsoft.Web/serverfarms@2024-04-01' = {
  name: 'asp-${prefix}-${suffix}'
  location: location
  kind: 'functionapp'
  sku: {
    tier: 'FlexConsumption'
    name: 'FC1'
  }
  properties: {
    reserved: true
  }
}

resource site 'Microsoft.Web/sites@2024-04-01' = {
  name: functionAppName
  location: location
  kind: 'functionapp,linux'
  identity: { type: 'SystemAssigned' }
  properties: {
    serverFarmId: plan.id
    httpsOnly: true
    siteConfig: {
      minTlsVersion: '1.2'
      ftpsState: 'Disabled'
      cors: {
        allowedOrigins: [ spoRootUrl, 'https://teams.microsoft.com' ]
        supportCredentials: false
      }
    }
    functionAppConfig: {
      deployment: {
        storage: {
          type: 'blobContainer'
          value: '${storage.properties.primaryEndpoints.blob}${deploymentContainer}'
          authentication: { type: 'SystemAssignedIdentity' }
        }
      }
      scaleAndConcurrency: {
        maximumInstanceCount: maximumInstanceCount
        instanceMemoryMB: 2048
      }
      runtime: {
        name: 'dotnet-isolated'
        version: '10.0'
      }
    }
  }
}

// Rollen der Managed Identity auf Storage und Application Insights
var storageRoles = [
  'b7e6dc6d-f1e8-4753-8033-0f276bb0955b' // Storage Blob Data Owner
  '974c5e8b-45b9-4653-ba55-5f855dd0fb88' // Storage Queue Data Contributor
  '0a9a7e1f-b9d0-4cc4-a60d-0319b160aaa3' // Storage Table Data Contributor
]

resource storageRoleAssignments 'Microsoft.Authorization/roleAssignments@2022-04-01' = [for roleId in storageRoles: {
  name: guid(storage.id, site.id, roleId)
  scope: storage
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roleId)
    principalId: site.identity.principalId
    principalType: 'ServicePrincipal'
  }
}]

resource insightsRole 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(insights.id, site.id, 'metrics-publisher')
  scope: insights
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', '3913510d-42f4-4e42-8a64-420c390055eb') // Monitoring Metrics Publisher
    principalId: site.identity.principalId
    principalType: 'ServicePrincipal'
  }
}

// ---------------------------------------------------------------- Entra: App-Registrierung der API
resource apiApp 'Microsoft.Graph/applications@v1.0' = {
  uniqueName: 'ups-sync-api-${suffix}'
  displayName: apiAppDisplayName
  signInAudience: 'AzureADMyOrg'
  identifierUris: [ identifierUri ]
  api: {
    requestedAccessTokenVersion: 2
    oauth2PermissionScopes: [
      {
        id: scopeId
        value: 'user_impersonation'
        type: 'User'
        isEnabled: true
        adminConsentDisplayName: 'Entra UPS Sync API verwenden'
        adminConsentDescription: 'Erlaubt dem SPFx-WebPart, den Sync-Dienst im Namen des angemeldeten Benutzers aufzurufen.'
        userConsentDisplayName: 'Entra UPS Sync API verwenden'
        userConsentDescription: 'Erlaubt dem WebPart, den Sync-Dienst in deinem Namen aufzurufen.'
      }
    ]
  }
  appRoles: [
    {
      id: adminRoleId
      value: adminRoleValue
      allowedMemberTypes: [ 'User' ]
      displayName: 'UPS Sync Administrator'
      description: 'Darf Sync-Profile verwalten, Läufe starten und Verzeichniserweiterungen anlegen.'
      isEnabled: true
    }
  ]
  // Die Managed Identity wird Besitzerin, damit sie mit Application.ReadWrite.OwnedBy Erweiterungen anlegen kann.
  owners: {
    relationships: [ site.identity.principalId ]
  }
}

resource apiSp 'Microsoft.Graph/servicePrincipals@v1.0' = {
  appId: apiApp.appId
  appRoleAssignmentRequired: true
  tags: [ 'WindowsAzureActiveDirectoryIntegratedApp' ]
}

resource adminAssignment 'Microsoft.Graph/appRoleAssignedTo@v1.0' = if (!empty(adminGroupObjectId)) {
  appRoleId: adminRoleId
  principalId: adminGroupObjectId
  resourceId: apiSp.id
}

// ---------------------------------------------------------------- Entra: Anwendungsberechtigungen der Managed Identity
resource graphSp 'Microsoft.Graph/servicePrincipals@v1.0' existing = {
  appId: '00000003-0000-0000-c000-000000000000'
}

resource spoSp 'Microsoft.Graph/servicePrincipals@v1.0' existing = {
  appId: '00000003-0000-0ff1-ce00-000000000000'
}

var graphRoleValues = [
  'User.ReadWrite.All'
  'GroupMember.Read.All'
  'Application.ReadWrite.OwnedBy'
]

resource graphAssignments 'Microsoft.Graph/appRoleAssignedTo@v1.0' = [for role in graphRoleValues: {
  appRoleId: filter(graphSp.appRoles, r => r.value == role)[0].id
  principalId: site.identity.principalId
  resourceId: graphSp.id
}]

resource spoAssignment 'Microsoft.Graph/appRoleAssignedTo@v1.0' = {
  appRoleId: filter(spoSp.appRoles, r => r.value == 'User.ReadWrite.All')[0].id
  principalId: site.identity.principalId
  resourceId: spoSp.id
}

// ---------------------------------------------------------------- App-Einstellungen und Authentifizierung
resource appSettings 'Microsoft.Web/sites/config@2024-04-01' = {
  parent: site
  name: 'appsettings'
  properties: {
    AzureWebJobsStorage__accountName: storage.name
    AzureWebJobsStorage__credential: 'managedidentity'
    APPLICATIONINSIGHTS_CONNECTION_STRING: insights.properties.ConnectionString
    APPLICATIONINSIGHTS_AUTHENTICATION_STRING: 'Authorization=AAD'
    UPSSYNC_TENANT_ID: tenantId
    UPSSYNC_SPO_ADMIN_URL: spoAdminUrl
    UPSSYNC_STORAGE_ACCOUNT: storage.name
    UPSSYNC_EXTENSION_APP_OBJECT_ID: apiApp.id
    UPSSYNC_EXTENSION_APP_ID: apiApp.appId
    UPSSYNC_ADMIN_ROLE: adminRoleValue
  }
  dependsOn: [ storageRoleAssignments ]
}

// Easy Auth prüft das Token (Aussteller, Zielgruppe, Signatur). Anonyme Anfragen lässt die Plattform durch,
// die Function antwortet dann selbst mit 401 – so funktionieren auch CORS-Preflight-Anfragen.
resource auth 'Microsoft.Web/sites/config@2024-04-01' = {
  parent: site
  name: 'authsettingsV2'
  properties: {
    platform: { enabled: true }
    globalValidation: {
      requireAuthentication: false
      unauthenticatedClientAction: 'AllowAnonymous'
    }
    identityProviders: {
      azureActiveDirectory: {
        enabled: true
        registration: {
          clientId: apiApp.appId
          openIdIssuer: '${environment().authentication.loginEndpoint}${tenantId}/v2.0'
        }
        validation: {
          allowedAudiences: [ apiApp.appId, identifierUri ]
        }
      }
    }
    login: {
      tokenStore: { enabled: false }
    }
  }
}

// ---------------------------------------------------------------- Optionale Warnung
resource actionGroup 'Microsoft.Insights/actionGroups@2023-01-01' = if (!empty(alertEmail)) {
  name: 'ag-${prefix}-${suffix}'
  location: 'global'
  properties: {
    groupShortName: 'upssync'
    enabled: true
    emailReceivers: [
      { name: 'Admin', emailAddress: alertEmail, useCommonAlertSchema: true }
    ]
  }
}

resource failedRunAlert 'Microsoft.Insights/scheduledQueryRules@2023-03-15-preview' = if (!empty(alertEmail)) {
  name: 'alert-${prefix}-failed-runs'
  location: location
  properties: {
    displayName: 'Entra UPS Sync: fehlgeschlagene Läufe'
    severity: 2
    enabled: true
    evaluationFrequency: 'PT1H'
    windowSize: 'PT1H'
    scopes: [ insights.id ]
    criteria: {
      allOf: [
        {
          query: 'traces | where severityLevel >= 3 and message startswith "Lauf"'
          timeAggregation: 'Count'
          operator: 'GreaterThan'
          threshold: 0
          failingPeriods: { numberOfEvaluationPeriods: 1, minFailingPeriodsToAlert: 1 }
        }
      ]
    }
    actions: {
      actionGroups: [ actionGroup.id ]
    }
  }
}

// ---------------------------------------------------------------- Ausgaben
var apiUrl = 'https://${site.properties.defaultHostName}/api'

output functionAppName string = site.name
output apiUrl string = apiUrl
output appIdUri string = identifierUri
output apiAppId string = apiApp.appId
output apiAppObjectId string = apiApp.id
output apiServicePrincipalId string = apiSp.id
output managedIdentityPrincipalId string = site.identity.principalId
@description('Verbindungscode für den Einrichtungsassistenten im WebPart (enthält keine Geheimnisse)')
output setupCode string = base64(string({
  apiUrl: apiUrl
  appIdUri: identifierUri
  apiAppId: apiApp.appId
  apiServicePrincipalId: apiSp.id
  apiAppDisplayName: apiAppDisplayName
}))
