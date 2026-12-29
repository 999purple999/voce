# VOCE Studio — single entry point for local commands and CI recipes.
# Native tools keep their own configuration: Gradle, MSBuild and CMake.

set windows-shell := ["powershell.exe", "-NoLogo", "-NoProfile", "-Command"]
set shell := ["sh", "-eu", "-c"]

py := if os() == "windows" { "python" } else { "python3" }
mlpy := if os() == "windows" { "ml\\.venv\\Scripts\\python.exe" } else { "ml/.venv/bin/python" }

default:
    @just --list

bootstrap:
    @{{py}} scripts/bootstrap.py

build-native:
    @powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -File scripts/build_native.ps1 -Configuration Release -Architecture x64

build-windows: build-native
    @dotnet publish windows/Voce.Desktop/Voce.Desktop.csproj -c Release -r win-x64 --self-contained false -o windows/bin/voce-publish --nologo
    @{{py}} scripts/write_publish_manifest.py --publish-dir windows/bin/voce-publish --out artifacts/windows/publish-manifest.json

download-models:
    @{{py}} scripts/models.py runtime

export-models:
    @{{py}} scripts/models.py export

test-models:
    @{{mlpy}} scripts/verify_runtime_models.py

build-android: download-models
    @{{ if os() == "windows" { "Set-Location android; & .\\gradlew.bat --no-daemon --console=plain :app:assembleDebug; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }" } else { "cd android && sh ./gradlew --no-daemon --console=plain :app:assembleDebug" } }}
    @{{py}} scripts/copy_apk.py

test-windows: build-native
    @dotnet test windows/Voce.Tests/Voce.Tests.csproj -c Release --filter "Category!=Performance" --logger "trx;LogFileName=windows-functional.trx" --results-directory artifacts/test-results/windows --nologo

test-perf: build-native
    @dotnet test windows/Voce.Tests/Voce.Tests.csproj -c Release --filter "Category=Performance" --logger "trx;LogFileName=windows-performance.trx" --logger "console;verbosity=normal" --results-directory artifacts/test-results/windows-performance --nologo

test-android: download-models
    @{{ if os() == "windows" { "Set-Location android; & .\\gradlew.bat --no-daemon --console=plain testDebugUnitTest; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }" } else { "cd android && sh ./gradlew --no-daemon --console=plain testDebugUnitTest" } }}
    @{{py}} scripts/collect_gradle_reports.py

test: test-windows test-android

package-windows: build-windows
    @powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -File scripts/build-msix.ps1 -PublishDir windows/bin/voce-publish -OutMsix windows/dist/Voce.Desktop.msix
    @{{py}} scripts/write_publish_manifest.py --publish-dir windows/bin/voce-publish --out artifacts/windows/publish-manifest.json --msix windows/dist/Voce.Desktop.msix

# Explicit local/admin and specialist actions (never dependencies of build/test).
allow-firewall:
    @powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -File windows/scripts/Allow-VoceFirewallPermanent.ps1

register-vcam source_com_dir="windows/bin/voce-publish":
    @powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -File scripts/update-vcam-com.ps1 -SourceComDir "{{source_com_dir}}"

profile-hyperos duration="10" out_dir="artifacts/perf/hyperos":
    @powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -File scripts/profile_hyperos.ps1 -DurationSec {{duration}} -OutDir "{{out_dir}}"

gen-luts out_dir="windows/Assets/Luts":
    @{{py}} scripts/generate_luts.py --out-dir "{{out_dir}}"

gen-vectors:
    @{{py}} scripts/gen_vectors.py

measure-latency *args:
    @{{py}} scripts/measure_e2e_latency.py {{args}}

lint-license:
    @{{py}} -m reuse lint

# Explicit publication of docs/wiki/*.md (requires the GitHub Wiki to have a first page).
publish-wiki:
    @{{py}} scripts/publish_wiki.py
