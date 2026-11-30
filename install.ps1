#Requires -Version 5.1
[CmdletBinding(SupportsShouldProcess)]
param()

$ErrorActionPreference = 'Stop'

$taskName = 'Xbox 360 Receiver Driver Repair'
$windows = [Environment]::GetFolderPath('Windows')
$installDir = Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'Xbox360 Receiver Repair'
$installedExe = Join-Path $installDir 'ReceiverRepair.exe'
$compiler = Join-Path $windows 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$source = Join-Path $PSScriptRoot 'src\ReceiverRepair.cs'
$inboxDriver = Join-Path $windows 'INF\xusb22.inf'

if ($PSVersionTable.PSEdition -ne 'Desktop' -or $env:PROCESSOR_ARCHITECTURE -ne 'AMD64') {
    throw 'Open 64-bit Windows PowerShell 5.1 to run this installer.'
}
foreach ($requiredFile in @($compiler, $source, $inboxDriver)) {
    if (-not (Test-Path -LiteralPath $requiredFile -PathType Leaf)) {
        throw "Required file is missing: $requiredFile"
    }
}
if (-not $PSCmdlet.ShouldProcess($taskName, "Install receiver repair in $installDir and register the SYSTEM task")) {
    return
}

$principal = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Open Windows PowerShell with Run as administrator, then try again.'
}

$existingTask = Get-ScheduledTask | Where-Object { $_.TaskName -eq $taskName -and $_.TaskPath -eq '\' }
if ($existingTask -or (Test-Path -LiteralPath $installDir)) {
    throw 'A receiver repair task or installation folder already exists. Run uninstall.ps1 before reinstalling.'
}

$eventChannel = 'Microsoft-Windows-Kernel-PnP/Configuration'
$eventFilter = "*[System[Provider[@Name='Microsoft-Windows-Kernel-PnP'] and EventID=400] and EventData[Data[@Name='DriverName']='null' and Data[@Name='DriverPackageId']='null']]"
$query = '<QueryList><Query Id="0" Path="{0}"><Select Path="{0}">{1}</Select></Query></QueryList>' -f $eventChannel, $eventFilter
$subscription = [Security.SecurityElement]::Escape($query)
$action = [Security.SecurityElement]::Escape($installedExe)
$workingDirectory = [Security.SecurityElement]::Escape($installDir)

# Windows Event Log cannot filter the instance ID by prefix. The helper checks the exact USB ID and code.
$taskXml = @"
<Task version="1.4" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
  <RegistrationInfo>
    <Description>Connect the Windows inbox Xbox 360 receiver driver to present USB VID_045E PID_0291 devices with problem code 28.</Description>
  </RegistrationInfo>
  <Triggers>
    <EventTrigger>
      <Enabled>true</Enabled>
      <Subscription>$subscription</Subscription>
      <Delay>PT2S</Delay>
    </EventTrigger>
    <BootTrigger>
      <Enabled>true</Enabled>
      <Delay>PT10S</Delay>
    </BootTrigger>
  </Triggers>
  <Principals>
    <Principal id="ReceiverRepair">
      <UserId>S-1-5-18</UserId>
      <RunLevel>HighestAvailable</RunLevel>
    </Principal>
  </Principals>
  <Settings>
    <MultipleInstancesPolicy>Queue</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <StartWhenAvailable>true</StartWhenAvailable>
    <AllowStartOnDemand>true</AllowStartOnDemand>
    <Enabled>true</Enabled>
    <ExecutionTimeLimit>PT2M</ExecutionTimeLimit>
  </Settings>
  <Actions Context="ReceiverRepair">
    <Exec>
      <Command>$action</Command>
      <WorkingDirectory>$workingDirectory</WorkingDirectory>
    </Exec>
  </Actions>
</Task>
"@

$directoryCreated = $false
$taskRegistered = $false
try {
    # The SYSTEM task runs only from a directory writable by SYSTEM and administrators.
    $directoryAcl = New-Object Security.AccessControl.DirectorySecurity
    $directoryAcl.SetSecurityDescriptorSddlForm('O:BAG:BAD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;0x1200a9;;;BU)')
    $null = [IO.Directory]::CreateDirectory($installDir, $directoryAcl)
    $directoryCreated = $true

    & $compiler /nologo /target:exe /platform:x64 /optimize+ "/out:$installedExe" $source
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $installedExe -PathType Leaf)) {
        throw "ReceiverRepair.exe could not be built (compiler exit code $LASTEXITCODE)."
    }

    $null = Register-ScheduledTask -TaskName $taskName -TaskPath '\' -Xml $taskXml -User 'SYSTEM'
    $taskRegistered = $true
    Start-ScheduledTask -TaskName $taskName -TaskPath '\'
    Write-Output "Installed '$taskName' and queued the initial receiver check."
}
catch {
    $installationError = $_
    try {
        if ($taskRegistered) {
            Unregister-ScheduledTask -TaskName $taskName -TaskPath '\' -Confirm:$false
        }
        if ($directoryCreated) {
            if (Test-Path -LiteralPath $installedExe) { Remove-Item -LiteralPath $installedExe }
            [IO.Directory]::Delete($installDir, $false)
        }
    }
    catch {
        Write-Warning "Installation cleanup did not finish: $($_.Exception.Message)"
    }
    throw $installationError
}
