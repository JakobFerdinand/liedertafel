targetScope = 'resourceGroup'

@description('Existing production dashboard Static Web App.')
param dashboardSiteName string = 'liedertafel-dashboard'

@description('GitHub App client ID, not its numeric app ID.')
@minLength(1)
param gitHubAppClientId string

@description('GitHub App private key (PEM), base64 encoded into a single line.')
@secure()
@minLength(1)
param gitHubAppPrivateKey string

@description('Snapshot of the current production settings to preserve, without retired keys.')
@secure()
param existingAppSettings object

resource dashboard 'Microsoft.Web/staticSites@2023-12-01' existing = {
  name: dashboardSiteName
}

resource appSettings 'Microsoft.Web/staticSites/config@2023-12-01' = {
  parent: dashboard
  name: 'appsettings'
  properties: union(existingAppSettings, {
    GitHubApp__ClientId: gitHubAppClientId
    GitHubApp__PrivateKey: gitHubAppPrivateKey
  })
}
