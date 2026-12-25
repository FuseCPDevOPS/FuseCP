#
# tool to fix Development WebConfigs after merge
# you MUST set $devroot to the base of your source tree... script will tell you if you've not set it right
#
$devroot = "C:\Rich"
#
if (-not (Get-Item "$devroot\FuseCP\Sources\FuseCP.WebPortal\Web.config") ) {
    $wshell = New-Object -ComObject Wscript.Shell
    $wshell.Popup("devroot is invalid",0,"Done",0x1) 
    exit
}


#Base (working) Install
# Prefer the renamed install folders; fall back to pre-rename locations so the
# tool works against both current and older local installations.
function Find-InstalledConfig([string[]]$candidates) {
	foreach ($candidate in $candidates) {
		if (Test-Path $candidate) { return $candidate }
	}
	return $null
}
$solidPortalPath = Find-InstalledConfig @("C:\FuseCP\Portal\Web.config")
$solidEnterprisePath = Find-InstalledConfig @("C:\FuseCP\Core\Web.config", "C:\FuseCP\Enterprise Server\Web.config", "C:\FuseCP\EnterpriseServer\Web.config")
$solidServerPath = Find-InstalledConfig @("C:\FuseCP\Agent\Web.config", "C:\FuseCP\Server\Web.config")
if (-not $solidPortalPath -or -not $solidEnterprisePath -or -not $solidServerPath) {
	Write-Host "Missing installed base configs under C:\FuseCP (Portal / Core / Agent)."
	exit
}
[xml]$SolidPortal = Get-Content -Path $solidPortalPath
[xml]$SolidEnterprise = Get-Content -Path $solidEnterprisePath
[xml]$SolidServer = Get-Content -Path $solidServerPath

#Dev (post merge) files
[xml]$devPortal = Get-Content -Path "$devroot\FuseCP\Sources\FuseCP.WebPortal\Web.config"
[xml]$devEnterprise = Get-Content -Path "$devroot\FuseCP\Sources\FuseCP.Core\Web.config"
[xml]$devServer = Get-Content -Path "$devroot\FuseCP\Sources\FuseCP.Agent\Web.config"

# Portal Web Config - session validation key
$SolidPortal.configuration.appSettings.add | ForEach { if ( $_.key -eq "SessionValidationKey" ) {$hold = $_.value } }
$devPortal.configuration.appSettings.add | ForEach { if ( $_.key -eq "SessionValidationKey" ) { $_.value = $hold } }

# Enterprise WebConfig - connection string and crypto key
$devEnterprise.configuration.connectionStrings.add.connectionString = $SolidEnterprise.configuration.connectionStrings.add.connectionString
$SolidEnterprise.configuration.appSettings.add | ForEach { if ( $_.key -eq "FuseCP.CryptoKey" ) {$hold = $_.value } }
$devEnterprise.configuration.appSettings.add | ForEach { if ( $_.key -eq "FuseCP.CryptoKey" ) { $_.value = $hold } }

# Agent WebConfig - server password (source may use the pre-rename FuseCP.server section)
$solidAgentSection = $SolidServer.configuration.'FuseCP.agent'
if (-not $solidAgentSection) { $solidAgentSection = $SolidServer.configuration.'FuseCP.server' }
$devServer.configuration.'FuseCP.agent'.security.password.value = $solidAgentSection.security.password.value

# backup existing files w/ timestamp just in case of overwrite, so they can be restored if something really goes wrong
$t = get-date -format "yyyyMMddhhmss"
Rename-Item "$devroot\FuseCP\Sources\FuseCP.WebPortal\Web.config"        "$devroot\FuseCP\Sources\FuseCP.WebPortal\Web.config-Git-$t"
Rename-Item "$devroot\FuseCP\Sources\FuseCP.Core\Web.config" "$devroot\FuseCP\Sources\FuseCP.Core\Web.config-Git-$t"
Rename-Item "$devroot\FuseCP\Sources\FuseCP.Agent\Web.config"           "$devroot\FuseCP\Sources\FuseCP.Agent\Web.config-Git-$t"

# write out new configs
$devPortal.save("$devroot\FuseCP\Sources\FuseCP.WebPortal\Web.config")
$devEnterprise.save("$devroot\FuseCP\Sources\FuseCP.Core\Web.config")
$devServer.Save("$devroot\FuseCP\Sources\FuseCP.Agent\Web.config")
