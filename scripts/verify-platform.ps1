#Requires -Version 5.1
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

# Resolve .NET 11 SDK
$localDotnet = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet'
if (Test-Path (Join-Path $localDotnet 'dotnet.exe')) {
    $env:DOTNET_ROOT = $localDotnet
    $env:PATH = "$localDotnet;$env:PATH"
}

$dotnetVersion = (& dotnet --version 2>$null)
if ($LASTEXITCODE -ne 0 -or -not ($dotnetVersion -like '11.*')) {
    throw "ERROR: .NET 11 SDK is required, found '$dotnetVersion'."
}

$platRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
Push-Location $platRoot
$tmpCache = $null

try {
    Write-Host '=== [Platform 1/7] Strict 6-project Maguire.Platform invariant & git ignore check ==='
    $csprojFiles = @(Get-ChildItem -Path $platRoot -Filter '*.csproj' -Recurse -File | Where-Object { $_.FullName -notmatch '[\\/](node_modules|bin|obj)[\\/]' })
    if ($csprojFiles.Count -ne 6) {
        throw "ERROR: Expected strictly 6 Platform .csproj files, found $($csprojFiles.Count)"
    }
    $gitOk = (& git rev-parse --is-inside-work-tree 2>$null)
    if ($LASTEXITCODE -eq 0 -and $gitOk -eq 'true') {
        $ignoredCsproj = @(& git ls-files --others --ignored --exclude-standard '*.csproj')
        if ($LASTEXITCODE -ne 0) {
            throw "ERROR: git ls-files ignored check failed (exit=$LASTEXITCODE)"
        }
        if ($ignoredCsproj.Count -gt 0 -and ($ignoredCsproj -join '').Trim().Length -gt 0) {
            throw "ERROR: Ignored .csproj files detected by git in Maguire.Platform: $($ignoredCsproj -join ', ')"
        }
        $trackedCsproj = @(& git ls-files '*.csproj')
        if ($LASTEXITCODE -ne 0) {
            throw "ERROR: git ls-files tracked check failed (exit=$LASTEXITCODE)"
        }
        if ($trackedCsproj.Count -ne 6) {
            throw "ERROR: Expected strictly 6 git-tracked/staged Platform .csproj files, found $($trackedCsproj.Count)"
        }
    }
    Write-Host "OK: Platform csproj = $($csprojFiles.Count)"

    Write-Host '=== [Platform 2/7] Zero cross-repository ProjectReference check ==='
    $crossRefPattern = '<ProjectReference\s+Include="[^"]*(\.\.[/\\]\.\.[/\\]\.\.[/\\]|Maguire\.(Abstractions|Sdk|Runtime|Frontier|Scheduling|Cluster|Transport|Assets|Parsing|Delivery|Hosting|Generators|Persistence|Storage|Coordination|Messaging|Host))'
    $crossRefs = @($csprojFiles | Select-String -Pattern $crossRefPattern)
    if ($crossRefs.Count -gt 0) {
        $crossRefs | ForEach-Object { Write-Host $_.Line }
        throw 'ERROR: Cross-repository ProjectReference detected in Maguire.Platform'
    }
    Write-Host 'OK: zero cross-repository ProjectReferences in Maguire.Platform'

    Write-Host '=== [Platform 3/7] Secret & credential scan ==='
    $secretPattern = '(AKIA[0-9A-Z]{16}|BEGIN (RSA|EC|OPENSSH) PRIVATE KEY)'
    $scanRoots = @('src', 'solutions', 'web\src') | ForEach-Object { Join-Path $platRoot $_ } | Where-Object { Test-Path $_ }
    $scanFiles = @($scanRoots | ForEach-Object {
        Get-ChildItem -Path $_ -Recurse -File | Where-Object {
            $_.Extension -ne '.md' -and $_.FullName -notmatch '[\\/](node_modules|dist|bin|obj)[\\/]'
        }
    })
    $secretHits = @($scanFiles | Select-String -Pattern $secretPattern)
    if ($secretHits.Count -gt 0) {
        $secretHits | ForEach-Object { Write-Host "$($_.Path):$($_.LineNumber): $($_.Line)" }
        throw 'ERROR: Potential credential pattern detected in Maguire.Platform!'
    }
    Write-Host 'OK: zero credential leaks detected'

    Write-Host '=== [Platform 4/7] Cold maguire.* cache --locked-mode restore ==='
    $tmpCache = Join-Path ([System.IO.Path]::GetTempPath()) ("maguire-plat-nuget-" + [Guid]::NewGuid().ToString('N'))
    $tmpPackages = Join-Path $tmpCache 'nuget-packages'
    New-Item -ItemType Directory -Path $tmpPackages -Force | Out-Null

    $userPackages = Join-Path $env:USERPROFILE '.nuget\packages'
    if (Test-Path $userPackages) {
        Get-ChildItem -Path $userPackages -Directory | ForEach-Object {
            if ($_.Name -notlike 'maguire.*') {
                $targetLink = Join-Path $tmpPackages $_.Name
                & cmd.exe /c "mklink /J `"$targetLink`" `"$($_.FullName)`"" >$null 2>&1
            }
        }
    }

    $origNugetPackages = $env:NUGET_PACKAGES
    $env:NUGET_PACKAGES = $tmpPackages
    try {
        & dotnet restore Maguire.Platform.slnx --locked-mode --packages $tmpPackages
        if ($LASTEXITCODE -ne 0) {
            throw "ERROR: Cold maguire.* cache --locked-mode restore failed (exit=$LASTEXITCODE)"
        }
        Write-Host 'OK: Cold maguire.* cache --locked-mode restore passed'

        Write-Host '=== [Platform 5/7] Platform Release build (0 warnings / 0 errors) ==='
        & dotnet build Maguire.Platform.slnx -c Release --no-restore -warnaserror
        if ($LASTEXITCODE -ne 0) {
            throw "ERROR: Platform Release build failed (exit=$LASTEXITCODE)"
        }
        Write-Host 'OK: Platform Release build succeeded (0 warnings / 0 errors)'

        Write-Host '=== [Platform 6/7] Platform Release tests (Architecture + Unit + PG16 Integration + Live Maguire.Host E2E) ==='
        if ([string]::IsNullOrWhiteSpace($env:MAGUIRE_EXTERNAL_HOST_DLL)) {
            $parentDir = Split-Path -Parent $platRoot
            foreach ($fwCandidate in @('Maguire', 'Maguire.Framework')) {
                $dllPath = Join-Path $parentDir "$fwCandidate\host\Maguire.Host\bin\Release\net11.0\Maguire.Host.dll"
                if (Test-Path $dllPath) {
                    $env:MAGUIRE_EXTERNAL_HOST_DLL = $dllPath
                    break
                }
            }
        }
        if (-not [string]::IsNullOrWhiteSpace($env:MAGUIRE_EXTERNAL_HOST_DLL)) {
            Write-Host "Using MAGUIRE_EXTERNAL_HOST_DLL = $env:MAGUIRE_EXTERNAL_HOST_DLL"
        }

        & dotnet test --solution Maguire.Platform.slnx -c Release --no-build --minimum-expected-tests 60
        if ($LASTEXITCODE -ne 0) {
            throw "ERROR: Platform Release tests failed (exit=$LASTEXITCODE)"
        }
    }
    finally {
        $env:NUGET_PACKAGES = $origNugetPackages
    }

    Write-Host '=== [Platform 7/7] Platform Vue 3 + TypeScript + Highcharts + vxe-table frontend build (frozen pnpm) & Docker container cleanup check ==='
    $pnpmCmd = Get-Command pnpm -ErrorAction SilentlyContinue
    if ($null -eq $pnpmCmd) {
        throw 'ERROR: pnpm not found on PATH; frozen lockfile frontend build is BLOCKED.'
    }
    $origCorepackStrict = $env:COREPACK_ENABLE_STRICT
    $env:COREPACK_ENABLE_STRICT = '0'
    try {
        & pnpm --dir (Join-Path $platRoot 'web') --pm-on-fail=ignore install --frozen-lockfile
        if ($LASTEXITCODE -ne 0) {
            throw "ERROR: pnpm frozen install failed (exit=$LASTEXITCODE)"
        }
        & pnpm --dir (Join-Path $platRoot 'web') --pm-on-fail=ignore run build
        if ($LASTEXITCODE -ne 0) {
            throw "ERROR: frontend vue-tsc/vite build failed (exit=$LASTEXITCODE)"
        }
    }
    finally {
        $env:COREPACK_ENABLE_STRICT = $origCorepackStrict
    }

    $dockerCmd = Get-Command docker -ErrorAction SilentlyContinue
    if ($null -ne $dockerCmd) {
        $dockerOut = @(& docker ps -a --filter 'label=maguire.test=true' --format '{{.ID}} {{.Names}} {{.Status}}' 2>&1)
        if ($LASTEXITCODE -ne 0) {
            Write-Warning "WARNING: docker ps check exited with code $LASTEXITCODE (Docker daemon unreachable?): $($dockerOut -join '; ')"
        }
        else {
            $leakedContainers = @($dockerOut | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
            if ($leakedContainers.Count -gt 0) {
                throw "ERROR: Leaked maguire.test=true Docker containers detected:`n$($leakedContainers -join "`n")"
            }
            Write-Host 'OK: 0 leaked maguire.test=true Docker containers'
        }
    }

    Write-Host '=== ALL MAGUIRE.PLATFORM CHECKS PASSED ==='
}
finally {
    if ($tmpCache -and (Test-Path $tmpCache)) {
        # Remove directory junctions safely without deleting targets in ~/.nuget/packages!
        $tmpPkgRoot = Join-Path $tmpCache 'nuget-packages'
        if (Test-Path $tmpPkgRoot) {
            Get-ChildItem -Path $tmpPkgRoot -Force | ForEach-Object {
                if ($_.Attributes -band [System.IO.FileAttributes]::ReparsePoint) {
                    & cmd.exe /c "rmdir `"$($_.FullName)`"" >$null 2>&1
                }
            }
        }
        Remove-Item -Path $tmpCache -Recurse -Force -ErrorAction SilentlyContinue
    }
    Pop-Location
}
