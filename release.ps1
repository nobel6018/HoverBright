# 새 버전 릴리스: src\Version.cs의 버전을 올리고 커밋한 뒤 실행하세요.
# 빌드 → 태그(v<버전>) 푸시 → GitHub 릴리스에 HoverBright.exe 업로드.
# 실행 중인 HoverBright는 몇 시간 안에(또는 트레이 메뉴 '업데이트 확인'으로) 새 버전으로 바뀝니다.
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

$m = Select-String -Path src\Version.cs -Pattern 'AssemblyVersion\("(\d+)\.(\d+)\.(\d+)' | Select-Object -First 1
if (-not $m) { throw 'src\Version.cs에서 버전을 찾지 못했습니다.' }
$g = $m.Matches[0].Groups
$version = "$($g[1].Value).$($g[2].Value).$($g[3].Value)"
$tag = "v$version"

if (git status --porcelain) { throw '커밋되지 않은 변경이 있습니다. 먼저 커밋하세요.' }
if (git tag --list $tag) { throw "$tag 태그가 이미 있습니다. src\Version.cs의 버전을 올리세요." }

& "$PSScriptRoot\build.cmd"
if ($LASTEXITCODE -ne 0) { throw '빌드 실패' }
$built = (Get-Item bin\HoverBright.exe).VersionInfo.FileVersion
if (-not $built.StartsWith($version)) { throw "빌드된 exe 버전($built)이 $version 과 다릅니다." }

git push
git tag $tag
git push origin $tag
gh release create $tag bin\HoverBright.exe --title "HoverBright $tag" --generate-notes
Write-Host "Released $tag"
