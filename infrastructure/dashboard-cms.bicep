targetScope = 'resourceGroup'

@description('Existing production dashboard Static Web App.')
param dashboardSiteName string = 'liedertafel-dashboard'

@description('GitHub App client ID, not its numeric app ID.')
@minLength(1)
param cmsGitHubClientId string

@description('GitHub App OAuth client secret, not a PEM private key or access token.')
@secure()
@minLength(1)
param cmsGitHubClientSecret string

@description('Snapshot of all current production settings. Preserve settings owned elsewhere.')
@secure()
param existingAppSettings object

@description('Production CMS hostnames allowed to receive a user access token.')
@minLength(1)
param cmsAllowedOrigins array = [
  'dashboard.liedertafel-mining.at'
]

resource dashboard 'Microsoft.Web/staticSites@2023-12-01' existing = {
  name: dashboardSiteName
}

resource appSettings 'Microsoft.Web/staticSites/config@2023-12-01' = {
  parent: dashboard
  name: 'appsettings'
  properties: union(existingAppSettings, {
    CmsAuth__GitHubClientId: cmsGitHubClientId
    CmsAuth__GitHubClientSecret: cmsGitHubClientSecret
    CmsAuth__AllowedOrigins: join(cmsAllowedOrigins, ',')
  })
}
