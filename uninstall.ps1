#Requires -Version 5.1
[CmdletBinding(SupportsShouldProcess)]
param()

$ErrorActionPreference = 'Stop'

$taskName = 'Xbox 360 Receiver Driver Repair'
$installDir = Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'Xbox360 Receiver Repair'
$installedExe = Join-Path $installDir 'ReceiverRepair.exe'

if ($PSVersionTable.PSEdition -ne 'Desktop' -or $env:PROCESSOR_ARCHITECTURE -ne 'AMD64') {
    throw 'Open 64-bit Windows PowerShell 5.1 to run this uninstaller.'
}
if (-not $PSCmdlet.ShouldProcess($taskName, "Remove the recovery task and its helper in $installDir")) {
    return
}

$principal = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Open Windows PowerShell with Run as administrator, then try again.'
}

$task = Get-ScheduledTask | Where-Object { $_.TaskName -eq $taskName -and $_.TaskPath -eq '\' }
if ($task -and (@($task.Actions).Count -ne 1 -or $task.Actions[0].Execute -ne $installedExe)) {
    throw "The existing task does not run $installedExe. Inspect it in Task Scheduler before removing it."
}

$directory = Get-Item -LiteralPath $installDir -Force -ErrorAction SilentlyContinue
if ($directory) {
    if (-not $directory.PSIsContainer -or ($directory.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "The installation path is not a standard directory: $installDir"
    }
    $unexpected = Get-ChildItem -LiteralPath $installDir -Force | Where-Object {
        $_.Name -ne 'ReceiverRepair.exe' -or $_.PSIsContainer -or
            ($_.Attributes -band [IO.FileAttributes]::ReparsePoint)
    }
    if ($unexpected) {
        throw "The installation directory contains unexpected files. Inspect $installDir before removing it."
    }
}

if ($task) {
    Unregister-ScheduledTask -TaskName $taskName -TaskPath '\' -Confirm:$false
}
if ($directory) {
    if (Test-Path -LiteralPath $installedExe) { Remove-Item -LiteralPath $installedExe }
    [IO.Directory]::Delete($installDir, $false)
}
Write-Output 'Receiver autofix is removed.'
