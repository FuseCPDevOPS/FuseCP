param(
    [Parameter(Mandatory)]
    [string] $PortalAssemblyPath
)

$ErrorActionPreference = 'Stop'
if ([Environment]::Version.Major -lt 10) {
    throw 'This test requires PowerShell running on .NET 10 or later.'
}

$repository = Split-Path -Parent (Split-Path -Parent (Split-Path -Parent $PSScriptRoot))
$project = Join-Path $repository 'FuseCP\Sources\FuseCP.WebPortal\FuseCP.WebPortal.csproj'
$assemblyPath = (Resolve-Path -LiteralPath $PortalAssemblyPath).Path
$assemblyDirectory = Split-Path -Parent $assemblyPath
$context = [System.Runtime.Loader.AssemblyLoadContext]::new('PortalDefaultPageTest', $true)
try {
    $web = $context.LoadFromAssemblyPath((Join-Path $assemblyDirectory 'System.Web.dll'))
    $portal = $context.LoadFromAssemblyPath($assemblyPath)
    $page = $portal.GetType('FuseCP.WebPortal.DefaultPage', $true)
    $field = $page.GetField('htmltheme', [System.Reflection.BindingFlags]'Instance,NonPublic')
    if ($null -eq $field) {
        throw 'DefaultPage does not declare the htmltheme field.'
    }

    foreach ($name in @('HtmlElement', 'HtmlGenericControl')) {
        $control = $web.GetType("System.Web.UI.HtmlControls.$name", $true)
        if (!$field.FieldType.IsAssignableFrom($control)) {
            throw "DefaultPage.htmltheme cannot accept $name."
        }
    }

    $items = & dotnet msbuild $project '-getItem:AspNetControls'
    if ($LASTEXITCODE -ne 0) {
        throw "Could not evaluate portal designer items (exit $LASTEXITCODE)."
    }
    $designerItems = ($items | ConvertFrom-Json).Items.AspNetControls
    if (@($designerItems | Where-Object { $_.Identity -ieq 'Default.aspx' }).Count -ne 0) {
        throw 'Default.aspx must not be regenerated with an incompatible htmltheme declaration.'
    }

    Write-Output 'Portal DefaultPage compatibility checks passed.'
}
finally {
    $context.Unload()
}
