// safefly-copilot: skill:task-plan v1
// safefly-copilot-run-id: 23137a43-e7fd-40c3-9836-5f6ef69dd421

targetScope = 'resourceGroup'

@description('Region approved for the regional embedding deployment.')
param location string = resourceGroup().location

@description('Region approved for Free Search; defaults to the embedding region.')
param searchLocation string = location

@minLength(2)
@maxLength(60)
param searchServiceName string

@minLength(2)
@maxLength(64)
param openAIAccountName string

@description('Object ID of the human user in the resource tenant, not an app/client ID.')
@minLength(36)
@maxLength(36)
param userPrincipalId string

param embeddingDeploymentName string = 'text-embedding-3-small'

@description('Regional Standard capacity units. Verify a supported low value and quota before deployment; this is not a spending cap.')
@minValue(1)
param embeddingCapacity int

resource search 'Microsoft.Search/searchServices@2025-05-01' = {
  name: searchServiceName
  location: searchLocation
  sku: {
    name: 'free'
  }
  properties: {
    disableLocalAuth: true
    publicNetworkAccess: 'Enabled'
  }
}

resource openAI 'Microsoft.CognitiveServices/accounts@2025-06-01' = {
  name: openAIAccountName
  location: location
  kind: 'OpenAI'
  identity: {
    type: 'SystemAssigned'
  }
  sku: {
    name: 'S0'
  }
  properties: {
    customSubDomainName: openAIAccountName
    disableLocalAuth: true
    publicNetworkAccess: 'Enabled'
  }
}

resource embedding 'Microsoft.CognitiveServices/accounts/deployments@2025-06-01' = {
  parent: openAI
  name: embeddingDeploymentName
  sku: {
    name: 'Standard'
    capacity: embeddingCapacity
  }
  properties: {
    model: {
      format: 'OpenAI'
      name: 'text-embedding-3-small'
      version: '1'
    }
    versionUpgradeOption: 'NoAutoUpgrade'
  }
}

var searchRoles = [
  '7ca78c08-252a-4471-8644-bb5ff32d4ba0' // Search Service Contributor
  '8ebe5a00-799e-43f5-93ac-243d3dce84a7' // Search Index Data Contributor
]

resource searchAssignments 'Microsoft.Authorization/roleAssignments@2022-04-01' = [for roleId in searchRoles: {
  name: guid(search.id, userPrincipalId, roleId)
  scope: search
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roleId)
    principalId: userPrincipalId
    principalType: 'User'
  }
}]

var openAIUserRole = '5e0bd9bd-7b93-4f28-af87-19fc36ad61bd'
resource openAIAssignment 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(openAI.id, userPrincipalId, openAIUserRole)
  scope: openAI
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', openAIUserRole)
    principalId: userPrincipalId
    principalType: 'User'
  }
}

output searchEndpoint string = 'https://${search.name}.search.windows.net/'
output openAIEndpoint string = openAI.properties.endpoint
output embeddingDeployment string = embedding.name
output embeddingModel string = 'text-embedding-3-small'
output embeddingVersion string = '1'
output dimensions int = 1536
