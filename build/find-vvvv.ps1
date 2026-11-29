# The newest installed vvvv gamma's vvvv.exe (for start.bat): by version, not by folder name (7.10 after 7.9,
# a release after its previews). Prints nothing when there is none.
$root = Join-Path $env:ProgramFiles 'vvvv'
if (-not (Test-Path $root)) { return }
Get-ChildItem -Path $root -Directory -Filter 'vvvv_gamma_*' |
    ForEach-Object { Join-Path $_.FullName 'vvvv.exe' } |
    Where-Object { Test-Path $_ } |
    Sort-Object {
        $info = (Get-Item $_).VersionInfo
        $file = [version]$info.FileVersion
        # previews: 2026.8.0-399+hash; a release (2025.7.0.1+hash) is newer than every preview of its version
        $build = if ($info.ProductVersion -match '-(\d+)\+') { [int]$Matches[1] } else { 1000000 + [math]::Max($file.Revision, 0) }
        '{0:D5}.{1:D3}.{2:D3}.{3:D8}' -f $file.Major, $file.Minor, $file.Build, $build
    } |
    Select-Object -Last 1
