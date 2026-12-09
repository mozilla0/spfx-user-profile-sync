#Requires -Version 7
<#
.SYNOPSIS
    Stellt Entra UPS Sync bereit: Azure-Ressourcen, App-Registrierung, Berechtigungen der Managed Identity,
    Function-Code und optional das SPFx-Paket im App-Katalog.

.DESCRIPTION
    Verwendet die Azure CLI (az) und Bicep mit der Microsoft-Graph-Erweiterung. Das Script ist idempotent:
    erneut ausführen repariert fehlende Berechtigungen oder aktualisiert den Code.

    Benötigte Rechte des ausführenden Kontos:
      - Owner (oder Contributor + User Access Administrator) auf Abo bzw. Ressourcengruppe
      - Entra-Rolle «Privileged Role Administrator» oder «Global Administrator»
        (Anwendungsberechtigungen für die Managed Identity, App-Registrierung)
      - Für -SppkgPath zusätzlich SharePoint-Administrator (PnP.PowerShell)

    Erteilte Anwendungsberechtigungen der Managed Identity:
      Microsoft Graph:  User.ReadWrite.All, GroupMember.Read.All, Application.ReadWrite.OwnedBy
      SharePoint:       User.ReadWrite.All

.EXAMPLE
    ./Deploy-UpsSync.ps1 -TenantName contoso -ResourceGroup rg-ups-sync-prod -Location switzerlandnorth -WhatIf

.EXAMPLE
    ./Deploy-UpsSync.ps1 -TenantName contoso -ResourceGroup rg-ups-sync-prod -Location switzerlandnorth `
        -AdminGroupObjectId 11111111-2222-3333-4444-555555555555 -AlertEmail it@contoso.ch

.EXAMPLE
    # Nur Code aktualisieren (Infrastruktur unverändert)
    ./Deploy-UpsSync.ps1 -TenantName contoso -ResourceGroup rg-ups-sync-prod -CodeOnly
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)][ValidatePattern('^[a-z0-9-]+$')][string] $TenantName,
    [Parameter(Mandatory)][string] $ResourceGroup,
    [string] $Location = 'switzerlandnorth',
    [string] $SubscriptionId,
    [ValidatePattern('^[a-z0-9]{1,10}$')][string] $Prefix = 'upssync',
    [string] $AdminGroupObjectId = '',
    [string] $AlertEmail = '',
    [string] $ApiAppDisplayName = 'Entra UPS Sync API',
    # Fertiges Paket (z. B. aus einem GitHub-Release); sonst wird service/src gebaut.
    [string] $PackagePath,
    # Optional: SPFx-Paket gleich in den Tenant-App-Katalog hochladen (PnP.PowerShell nötig)
    [string] $SppkgPath,
    # Client-ID einer eigenen PnP-App-Registrierung für die interaktive Anmeldung
    [string] $PnPClientId,
    [switch] $CodeOnly
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$logFile = Join-Path ([System.IO.Path]::GetTempPath()) "upssync-deploy-$(Get-Date -Format 'yyyyMMdd-HHmmss').log"

function Write-Step([string] $Text, [string] $Color = 'Cyan') {
    $line = "[{0:HH:mm:ss}] {1}" -f (Get-Date), $Text
    Write-Host $line -ForegroundColor $Color
    Add-Content -Path $logFile -Value $line
}

function Invoke-Az {
    param([Parameter(ValueFromRemainingArguments)] [string[]] $Arguments)
    for ($attempt = 1; $attempt -le 4; $attempt++) {
        $output = & az @Arguments 2>&1
        if ($LASTEXITCODE -eq 0) { return ($output | Where-Object { $_ -isnot [System.Management.Automation.ErrorRecord] }) -join "`n" }
        $text = ($output | Out-String)
        Add-Content -Path $logFile -Value $text
        if ($text -match 'TooManyRequests|429|temporarily|Conflict' -and $attempt -lt 4) {
            Start-Sleep -Seconds ([math]::Pow(2, $attempt) * 5); continue
        }
        throw "az $($Arguments -join ' ') fehlgeschlagen:`n$text"
    }
}

# ------------------------------------------------------------------ Voraussetzungen
Write-Step "Protokoll: $logFile" 'DarkGray'
if (-not (Get-Command az -ErrorAction SilentlyContinue)) { throw 'Azure CLI (az) nicht gefunden: https://aka.ms/azcli' }
try { $account = Invoke-Az account show -o json | ConvertFrom-Json }
catch { Write-Step 'Nicht angemeldet – starte az login' 'Yellow'; Invoke-Az login -o none | Out-Null; $account = Invoke-Az account show -o json | ConvertFrom-Json }
if ($SubscriptionId) { Invoke-Az account set --subscription $SubscriptionId | Out-Null; $account = Invoke-Az account show -o json | ConvertFrom-Json }
Write-Step "Abo: $($account.name) ($($account.id)), Tenant: $($account.tenantId)"
Invoke-Az bicep install 2>$null | Out-Null

$templateFile = Join-Path $root 'infra' 'main.bicep'
$deploymentName = 'upssync-' + (Get-Date -Format 'yyyyMMddHHmmss')

# ------------------------------------------------------------------ Infrastruktur
if (-not $CodeOnly) {
    if ($PSCmdlet.ShouldProcess($ResourceGroup, "Ressourcengruppe in $Location anlegen/prüfen")) {
        Invoke-Az group create -n $ResourceGroup -l $Location -o none | Out-Null
    }
    if ($PSCmdlet.ShouldProcess($ResourceGroup, 'Bicep-Bereitstellung (Azure-Ressourcen, App-Registrierung, Berechtigungen)')) {
        Write-Step 'Bereitstellung läuft (3–6 Minuten) …'
        $params = @(
            "tenantName=$TenantName", "location=$Location", "prefix=$Prefix",
            "apiAppDisplayName=$ApiAppDisplayName", "adminGroupObjectId=$AdminGroupObjectId", "alertEmail=$AlertEmail"
        )
        $result = Invoke-Az deployment group create -g $ResourceGroup -n $deploymentName -f $templateFile --parameters @params -o json | ConvertFrom-Json
        $outputs = $result.properties.outputs
    }
    else {
        Write-Step 'WhatIf: Vorschau der Änderungen' 'Yellow'
        & az deployment group what-if -g $ResourceGroup -f $templateFile --parameters "tenantName=$TenantName" "prefix=$Prefix" 2>&1 | Write-Host
        return
    }
}
else {
    $last = Invoke-Az deployment group list -g $ResourceGroup --query "[?starts_with(name,'upssync-') && properties.provisioningState=='Succeeded'] | sort_by(@, &properties.timestamp) | [-1]" -o json | ConvertFrom-Json
    if (-not $last) { throw "Keine erfolgreiche Bereitstellung in $ResourceGroup gefunden – ohne -CodeOnly ausführen." }
    $outputs = $last.properties.outputs
}
$functionApp = $outputs.functionAppName.value
Write-Step "Function App: $functionApp" 'Green'

# ------------------------------------------------------------------ Code
if ($PSCmdlet.ShouldProcess($functionApp, 'Function-Code bereitstellen')) {
    if (-not $PackagePath) {
        if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { throw '.NET 10 SDK nicht gefunden. Alternativ -PackagePath mit dem Release-Paket angeben.' }
        $publishDir = Join-Path ([System.IO.Path]::GetTempPath()) "upssync-publish-$([guid]::NewGuid().ToString('N').Substring(0,6))"
        Write-Step 'Baue Function (dotnet publish) …'
        & dotnet publish (Join-Path $root 'service' 'src' 'UpsSync.csproj') -c Release -o $publishDir --nologo | Add-Content -Path $logFile
        if ($LASTEXITCODE -ne 0) { throw "dotnet publish fehlgeschlagen – siehe $logFile" }
        $PackagePath = "$publishDir.zip"
        Compress-Archive -Path (Join-Path $publishDir '*') -DestinationPath $PackagePath -Force
    }
    Write-Step 'Lade Paket hoch …'
    # Rollen auf dem Storage brauchen nach der Erstbereitstellung einige Minuten.
    for ($i = 1; $i -le 6; $i++) {
        try { Invoke-Az functionapp deployment source config-zip -g $ResourceGroup -n $functionApp --src $PackagePath -o none | Out-Null; break }
        catch { if ($i -eq 6) { throw }; Write-Step "Noch nicht bereit (Rechte-Weitergabe), neuer Versuch in 30 s … ($i/6)" 'Yellow'; Start-Sleep -Seconds 30 }
    }
    Write-Step 'Code bereitgestellt.' 'Green'
}

# ------------------------------------------------------------------ SPFx-Paket (optional)
if ($SppkgPath) {
    if (-not (Get-Module -ListAvailable PnP.PowerShell)) { throw 'Für -SppkgPath wird PnP.PowerShell benötigt: Install-Module PnP.PowerShell -Scope CurrentUser' }
    if (-not $PnPClientId) { throw 'Für -SppkgPath bitte -PnPClientId (eigene PnP-App-Registrierung) angeben.' }
    if ($PSCmdlet.ShouldProcess("https://$TenantName-admin.sharepoint.com", 'SPFx-Paket in den App-Katalog hochladen')) {
        Import-Module PnP.PowerShell
        Connect-PnPOnline -Url "https://$TenantName-admin.sharepoint.com" -Interactive -ClientId $PnPClientId
        $app = Add-PnPApp -Path $SppkgPath -Scope Tenant -Publish -Overwrite -SkipFeatureDeployment
        Write-Step "SPFx-Paket veröffentlicht ($($app.Id))." 'Green'
        $pending = Get-PnPTenantServicePrincipalPermissionRequests | Where-Object { $_.Resource -eq $ApiAppDisplayName -and $_.Scope -eq 'user_impersonation' }
        foreach ($r in $pending) {
            if ($PSCmdlet.ShouldProcess($r.Resource, 'API-Zugriff genehmigen')) {
                Approve-PnPTenantServicePrincipalPermissionRequest -RequestId $r.Id -Force | Out-Null
                Write-Step 'API-Zugriff genehmigt.' 'Green'
            }
        }
    }
}

# ------------------------------------------------------------------ Zusammenfassung
Write-Host ''
Write-Step '=== Fertig ===' 'Green'
Write-Host "Dienst-URL:        $($outputs.apiUrl.value)"
Write-Host "App-ID-URI:        $($outputs.appIdUri.value)"
Write-Host "API-App (Client):  $($outputs.apiAppId.value)"
Write-Host ''
Write-Host 'Verbindungscode für den Einrichtungsassistenten im WebPart:' -ForegroundColor Yellow
Write-Host $outputs.setupCode.value
Write-Host ''
Write-Host 'Nächste Schritte:'
Write-Host '  1. SPFx-Paket (entra-ups-sync-admin.sppkg) in den App-Katalog laden (falls nicht mit -SppkgPath erledigt)'
Write-Host '  2. WebPart auf einer Admin-Seite einfügen oder in Teams öffnen – der Assistent führt durch den Rest'
if (-not $AdminGroupObjectId) {
    Write-Host "  3. Rolle UpsSync.Admin zuweisen: Entra ID › Unternehmensanwendungen › $ApiAppDisplayName › Benutzer und Gruppen" -ForegroundColor Yellow
}
Write-Step "Protokoll gespeichert: $logFile" 'DarkGray'
