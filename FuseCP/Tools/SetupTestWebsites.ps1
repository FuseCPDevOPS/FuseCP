Import-Module WebAdministration

cd ..
$path = pwd
cd Tools

New-Website -Name "FuseCP Server" -Port 9003 -PhysicalPath "$path\Sources\FuseCP.Agent" -ErrorAction SilentlyContinue
New-Website -Name "FuseCP Core" -Port 9002 -PhysicalPath "$path\Sources\FuseCP.Core" -ErrorAction SilentlyContinue
New-Website -Name "FuseCP Portal" -Port 9001 -PhysicalPath "$path\Sources\FuseCP.WebPortal" -ErrorAction SilentlyContinue
	
	
	
