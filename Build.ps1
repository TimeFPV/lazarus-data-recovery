$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
$csc = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $csc)) { throw '64-bit .NET Framework compiler not present.' }
$engine = @('Storage.cs','Devices.cs','Ntfs.cs','Fat.cs','Recovery.cs','BrowserModel.cs','Diagnostics.cs','Clone.cs','DirectStorage.cs','DirectClone.cs')
& $csc /nologo /target:exe /platform:x64 "/out:$env:TEMP\LazarusMakeIcon.exe" /main:DiskRescue.MakeIcon /reference:System.Drawing.dll Brand.cs
if ($LASTEXITCODE -ne 0) { throw 'Icon compilation failed.' }
& "$env:TEMP\LazarusMakeIcon.exe" "$PSScriptRoot\Lazarus.ico" "$PSScriptRoot\LazarusLogo.png"
if ($LASTEXITCODE -ne 0) { throw 'Icon generation failed.' }
& $csc /nologo /target:winexe /platform:x64 /optimize+ /main:DiskRescue.Program /win32manifest:App.manifest /win32icon:Lazarus.ico /out:Lazarus.exe /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Management.dll @engine Brand.cs UiLayout.cs CloneUI.cs DirectUI.cs Program.cs
if ($LASTEXITCODE -ne 0) { throw 'App compilation failed.' }
& $csc /nologo /target:exe /platform:x64 /optimize+ /out:Lazarus.Tests.exe /reference:System.Management.dll @engine Test.cs FatTests.cs V3Tests.cs CloneTests.cs DirectTests.cs
if ($LASTEXITCODE -ne 0) { throw 'Test compilation failed.' }
& .\Lazarus.Tests.exe | Where-Object { $_ -notmatch '^Test output:' } | Tee-Object -FilePath TEST-RESULTS.txt
if ($LASTEXITCODE -ne 0) { throw 'Tests failed.' }
& .\Lazarus.Tests.exe --demo "$PSScriptRoot\Demos"
if ($LASTEXITCODE -ne 0) { throw 'Demo generation failed.' }
