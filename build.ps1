$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$bin = Join-Path $root "bin"
$deps = Join-Path $root "deps"
$src = Join-Path $root "src"

New-Item -ItemType Directory -Force -Path $bin | Out-Null
New-Item -ItemType Directory -Force -Path $deps | Out-Null

# Auto-fetch NuGet dependencies if missing (for fresh clones)
if (!(Test-Path "$deps\LibreHardwareMonitorLib.dll")) {
    Write-Host "Downloading LibreHardwareMonitorLib 0.9.6 and dependencies from NuGet..."
    $tmp = Join-Path $root "lib"
    New-Item -ItemType Directory -Force -Path $tmp | Out-Null

    $lhmZip = Join-Path $tmp "lhm.0.9.6.zip"
    Invoke-WebRequest -Uri "https://api.nuget.org/v3-flatcontainer/librehardwaremonitorlib/0.9.6/librehardwaremonitorlib.0.9.6.nupkg" -OutFile $lhmZip
    Expand-Archive -Path $lhmZip -DestinationPath "$tmp\lhm_pkg" -Force
    Copy-Item "$tmp\lhm_pkg\runtimes\win-x64\lib\net472\LibreHardwareMonitorLib.dll" -Destination $deps -Force

    $pkgs = @(
        @{ id = "system.memory"; ver = "4.6.3"; tfm = "net462" },
        @{ id = "system.buffers"; ver = "4.6.1"; tfm = "net462" },
        @{ id = "system.numerics.vectors"; ver = "4.6.1"; tfm = "net462" },
        @{ id = "system.runtime.compilerservices.unsafe"; ver = "6.1.2"; tfm = "net462" }
    )
    foreach ($p in $pkgs) {
        $zip = Join-Path $tmp "$($p.id).$($p.ver).zip"
        $ext = Join-Path $tmp $p.id
        Invoke-WebRequest -Uri "https://api.nuget.org/v3-flatcontainer/$($p.id)/$($p.ver)/$($p.id).$($p.ver).nupkg" -OutFile $zip
        Expand-Archive -Path $zip -DestinationPath $ext -Force
        Get-ChildItem "$ext\lib\$($p.tfm)\*.dll" -ErrorAction SilentlyContinue | Copy-Item -Destination $deps -Force
    }
    Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue
}

Copy-Item "$deps\*.dll" -Destination $bin -Force

$csc = "C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\Roslyn\csc.exe"
if (!(Test-Path $csc)) {
    $csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
}

$outExe = Join-Path $bin "GpuFanControl.exe"
& $csc `
    /nologo `
    /target:winexe `
    /platform:x64 `
    /optimize+ `
    /win32manifest:"$src\app.manifest" `
    /reference:System.dll `
    /reference:System.Core.dll `
    /reference:System.Drawing.dll `
    /reference:System.Windows.Forms.dll `
    /reference:System.Web.Extensions.dll `
    /reference:"$bin\LibreHardwareMonitorLib.dll" `
    /out:"$outExe" `
    "$src\Config.cs" `
    "$src\AdlSensor.cs" `
    "$src\FanController.cs" `
    "$src\TrayApp.cs"

if ($LASTEXITCODE -ne 0) {
    throw "Compilation failed with exit code $LASTEXITCODE"
}
Write-Host "Build succeeded: $outExe"
Get-Item $outExe | Select-Object Name, Length, LastWriteTime
