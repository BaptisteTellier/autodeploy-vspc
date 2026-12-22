@rem Builds the plugin package: UI, service, deployment engine (Go), then build\Autodeploy.Vspc.SeedIso.<version>.nupkg (signed when sign.p12 exists).
@rem Certificate: create_sign_certificate.ps1 creates a lab sign.p12 and sign.p12.password; for another certificate set SIGN_CERT_PASSWORD.
@echo off
setlocal
cd /d "%~dp0"

if exist .\build rmdir /s /q .\build

@rem Deployment engine (autodeploy-web, pinned submodule) for Windows
if not exist .\engine\autodeploy-web\go.mod git submodule update --init engine/autodeploy-web || exit /b 1
for /f %%c in ('git -C engine\autodeploy-web rev-parse --short HEAD') do set "ENGINE_COMMIT=%%c"
pushd .\engine\autodeploy-web
@rem Go 1.26.12 or later: earlier toolchains have known vulnerabilities in the standard library.
set "GOTOOLCHAIN=go1.26.12+auto"
set "CGO_ENABLED=0"
set "GOOS=windows"
set "GOARCH=amd64"
go build -trimpath -ldflags "-s -w -X main.commit=%ENGINE_COMMIT%" -o ..\bin\autodeploy-web.exe .\cmd\autodeploy-web || (popd & exit /b 1)
popd

@rem UI (Node 24)
pushd .\src\UI
call npm ci || (popd & exit /b 1)
call npm run build:production || (popd & exit /b 1)
popd

@rem Service, manifest, REST specification and package (.NET SDK 10; the UI is built above)
dotnet build .\src\Service\AutodeployVspc.Service.csproj -t:VspcPack -c Release -p:SkipPluginUiBuild=true || exit /b 1

set "CERT_PATH=sign.p12"
if not exist "%CERT_PATH%" (
    echo.
    echo The package in .\build is NOT signed: %CERT_PATH% not found.
    echo VSPC only installs signed packages. Run create_sign_certificate.ps1, or put your code signing certificate in %CERT_PATH%, then run build.bat again.
    exit /b 1
)

@rem Password: SIGN_CERT_PASSWORD, else sign.p12.password (written by create_sign_certificate.ps1)
if "%SIGN_CERT_PASSWORD%"=="" if exist "sign.p12.password" set /p SIGN_CERT_PASSWORD=<sign.p12.password
if "%SIGN_CERT_PASSWORD%"=="" (
    echo.
    echo No signing password: set SIGN_CERT_PASSWORD, or create the lab certificate with create_sign_certificate.ps1.
    exit /b 1
)

@rem Sign .nupkg file
dotnet nuget sign .\build\*.nupkg --certificate-path "%CERT_PATH%" --certificate-password "%SIGN_CERT_PASSWORD%" --timestamper http://timestamp.digicert.com || exit /b 1
echo.
echo Signed package:
dir /b .\build\*.nupkg
