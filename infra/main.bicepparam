using 'main.bicep'

// Beispielwerte – beim Aufruf über Deploy-UpsSync.ps1 werden sie überschrieben.
param tenantName = 'contoso'
param prefix = 'upssync'
param apiAppDisplayName = 'Entra UPS Sync API'
param adminGroupObjectId = ''
param alertEmail = ''
