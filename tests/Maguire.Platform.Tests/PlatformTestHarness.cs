using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Maguire.Abstractions.Identifiers;
using Maguire.Abstractions.Lifecycle;
using Maguire.Abstractions.Ports;
using Maguire.Platform.Application.Contracts;
using Maguire.Platform.Application.Ports;
using Maguire.Sdk.Client;
using Microsoft.Data.Sqlite;
using Npgsql;
using Xunit;

[assembly: AssemblyFixture(typeof(Maguire.Platform.Tests.PlatformTestAssemblyFixture))]

namespace Maguire.Platform.Tests;

public sealed class PlatformTestAssemblyFixture : IAsyncDisposable
{
    public ValueTask DisposeAsync()
    {
        try
        {
            SqliteConnection.ClearAllPools();
        }
        catch
        {
        }

        try
        {
            NpgsqlConnection.ClearAllPools();
        }
        catch
        {
        }

        PlatformTestHarness.CleanupEphemeralPgContainer();
        return ValueTask.CompletedTask;
    }
}

internal static class PlatformTestHarness
{
    private static readonly Lock PgInitLock = new();
    private static string? _resolvedPgAdminConn;
    private static string? _dockerPgContainerId;
    private static int _processExitRegistered;

    private static string PreferredConfiguration =>
#if DEBUG
        "Debug";
#else
        "Release";
#endif

    private static string FallbackConfiguration =>
#if DEBUG
        "Release";
#else
        "Debug";
#endif

    public static string GetPgConnectionBase()
    {
        string? explicitConn =
            Environment.GetEnvironmentVariable("MAGUIRE_TEST_PG_ADMIN_CONN")
            ?? Environment.GetEnvironmentVariable("MAGUIRE_TEST_PG");
        if (!string.IsNullOrWhiteSpace(explicitConn))
        {
            return explicitConn.Trim();
        }

        if (_resolvedPgAdminConn is not null)
        {
            return _resolvedPgAdminConn;
        }

        lock (PgInitLock)
        {
            if (_resolvedPgAdminConn is not null)
            {
                return _resolvedPgAdminConn;
            }

            const string localDefault = "Host=127.0.0.1;Port=5432;Database=postgres;Username=wong";
            if (CanOpenPgConnection($"{localDefault};Timeout=2"))
            {
                _resolvedPgAdminConn = localDefault;
                return _resolvedPgAdminConn;
            }

            _resolvedPgAdminConn = StartEphemeralDockerPg16();
            return _resolvedPgAdminConn;
        }
    }

    public static void CleanupEphemeralPgContainer()
    {
        string? containerId = Interlocked.Exchange(ref _dockerPgContainerId, null);
        if (string.IsNullOrWhiteSpace(containerId))
        {
            return;
        }

        try
        {
            NpgsqlConnection.ClearAllPools();
        }
        catch
        {
        }

        try
        {
            RunDockerCommand($"rm -f {containerId}", timeoutMs: 15_000);
        }
        catch
        {
        }
    }

    public static void DeleteDirectoryWithSqliteCleanup(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            return;
        }

        SqliteConnection.ClearAllPools();
        for (int attempt = 0; attempt < 12; attempt++)
        {
            try
            {
                if (!Directory.Exists(path))
                {
                    return;
                }

                Directory.Delete(path, recursive: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                SqliteConnection.ClearAllPools();
                if (attempt == 11)
                {
                    return;
                }

                GC.Collect();
                GC.WaitForPendingFinalizers();
                Thread.Sleep(60 * (attempt + 1));
            }
        }
    }

    private static bool CanOpenPgConnection(string connStr)
    {
        try
        {
            using NpgsqlConnection conn = new(connStr);
            conn.Open();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string StartEphemeralDockerPg16()
    {
        if (Interlocked.Exchange(ref _processExitRegistered, 1) == 0)
        {
            AppDomain.CurrentDomain.ProcessExit += static (_, _) => CleanupEphemeralPgContainer();
        }

        (int runExit, string runOut, string runErr) = RunDockerCommand(
            "run -d --rm --label maguire.test=true --label maguire.test.suite=platform " +
            "-e POSTGRES_USER=postgres -e POSTGRES_PASSWORD=maguire_test_pw -e POSTGRES_DB=postgres " +
            "-p 127.0.0.1::5432 postgres:16-alpine -c max_connections=200 -c fsync=off -c synchronous_commit=off",
            timeoutMs: 60_000);
        if (runExit != 0 || string.IsNullOrWhiteSpace(runOut))
        {
            throw new InvalidOperationException(
                $"Local PostgreSQL was unreachable and Docker postgres:16-alpine failed to start (exit={runExit}). Stderr: {runErr}");
        }

        string containerId = runOut.Trim().Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)[0].Trim();
        _dockerPgContainerId = containerId;

        try
        {
            (int portExit, string portOut, string portErr) = RunDockerCommand($"port {containerId} 5432/tcp", timeoutMs: 10_000);
            if (portExit != 0 || string.IsNullOrWhiteSpace(portOut))
            {
                throw new InvalidOperationException($"Failed to query mapped port for container '{containerId}': {portErr}");
            }

            string firstLine = portOut.Trim().Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)[0].Trim();
            int colonIdx = firstLine.LastIndexOf(':');
            if (colonIdx < 0 || !int.TryParse(firstLine[(colonIdx + 1)..], CultureInfo.InvariantCulture, out int hostPort))
            {
                throw new InvalidOperationException($"Unexpected docker port output '{firstLine}' for container '{containerId}'.");
            }

            string connStr = $"Host=127.0.0.1;Port={hostPort};Database=postgres;Username=postgres;Password=maguire_test_pw";
            DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(30);
            while (DateTimeOffset.UtcNow < deadline)
            {
                if (CanOpenPgConnection($"{connStr};Timeout=2"))
                {
                    return connStr;
                }

                Thread.Sleep(250);
            }

            throw new TimeoutException($"Ephemeral Docker postgres:16-alpine container '{containerId}' on 127.0.0.1:{hostPort} did not become ready within 30s.");
        }
        catch
        {
            CleanupEphemeralPgContainer();
            throw;
        }
    }

    private static (int ExitCode, string StdOut, string StdErr) RunDockerCommand(string arguments, int timeoutMs)
    {
        ProcessStartInfo psi;
        if (OperatingSystem.IsWindows())
        {
            string? dockerExe = FindExecutableOnPath("docker.exe");
            psi = dockerExe is not null
                ? new ProcessStartInfo(dockerExe, arguments)
                : new ProcessStartInfo("cmd.exe", $"/d /c docker {arguments}");
        }
        else
        {
            psi = new ProcessStartInfo("docker", arguments);
        }

        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;

        using Process proc = Process.Start(psi)
            ?? throw new InvalidOperationException($"Failed to start docker CLI with args '{arguments}'.");
        Task<string> outTask = proc.StandardOutput.ReadToEndAsync();
        Task<string> errTask = proc.StandardError.ReadToEndAsync();
        if (!proc.WaitForExit(timeoutMs))
        {
            try
            {
                proc.Kill(entireProcessTree: true);
            }
            catch
            {
            }

            throw new TimeoutException($"docker {arguments} timed out after {timeoutMs}ms.");
        }

        return (proc.ExitCode, outTask.GetAwaiter().GetResult(), errTask.GetAwaiter().GetResult());
    }

    private static string? FindExecutableOnPath(string fileName)
    {
        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathEnv))
        {
            return null;
        }

        foreach (string segment in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                string candidate = Path.Combine(segment, fileName);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
            catch
            {
            }
        }

        return null;
    }

    public static string FindPlatformRoot()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Maguire.Platform.slnx")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException("Could not locate Maguire.Platform.slnx from AppContext.BaseDirectory.");
    }

    public static (string PlatformRoot, string PlatformApiDll) LocatePlatformApiBinary()
    {
        string platformRoot = FindPlatformRoot();
        string[] configs = [PreferredConfiguration, FallbackConfiguration];

        string? platformApiDll = configs
            .Select(cfg => Path.Combine(platformRoot, "src", "Maguire.Platform.Api", "bin", cfg, "net11.0", "Maguire.Platform.Api.dll"))
            .FirstOrDefault(File.Exists);
        if (platformApiDll is null)
        {
            throw new FileNotFoundException("Maguire.Platform.Api.dll not found under src/Maguire.Platform.Api/bin.");
        }

        return (platformRoot, platformApiDll);
    }

    public static (string PlatformRoot, string HostDll, string PlatformApiDll, string EcommerceCsproj) LocateHostAndEcommerceBinaries()
    {
        (string platformRoot, string platformApiDll) = LocatePlatformApiBinary();

        string? hostDll = Environment.GetEnvironmentVariable("MAGUIRE_EXTERNAL_HOST_DLL");
        if (!string.IsNullOrWhiteSpace(hostDll))
        {
            hostDll = Path.GetFullPath(hostDll.Trim());
            if (!File.Exists(hostDll))
            {
                throw new FileNotFoundException($"MAGUIRE_EXTERNAL_HOST_DLL points to missing file: {hostDll}");
            }
        }
        else
        {
            string? siblingFrameworkRoot = null;
            string? parentDir = Directory.GetParent(platformRoot)?.FullName;
            if (parentDir is not null)
            {
                foreach (string siblingName in new[] { "Maguire.Framework", "Maguire" })
                {
                    string candidate = Path.Combine(parentDir, siblingName);
                    if (File.Exists(Path.Combine(candidate, "Maguire.Framework.slnx")))
                    {
                        siblingFrameworkRoot = candidate;
                        break;
                    }
                }
            }

            DirectoryInfo? fwDir = new(platformRoot);
            string? ancestorRepoRoot = null;
            while (fwDir is not null)
            {
                if (File.Exists(Path.Combine(fwDir.FullName, "Maguire.Framework.slnx")))
                {
                    ancestorRepoRoot = fwDir.FullName;
                    break;
                }

                fwDir = fwDir.Parent;
            }

            if (ancestorRepoRoot is null && siblingFrameworkRoot is null)
            {
                throw new InvalidOperationException(
                    "Could not locate Maguire.Framework.slnx in ancestor or sibling Maguire.Framework directories, and MAGUIRE_EXTERNAL_HOST_DLL is not set.");
            }

            string[] configs = [PreferredConfiguration, FallbackConfiguration];
            List<string> candidates = [];
            if (ancestorRepoRoot is not null)
            {
                foreach (string cfg in configs)
                {
                    candidates.Add(Path.Combine(ancestorRepoRoot, "host", "Maguire.Host", "bin", cfg, "net11.0", "Maguire.Host.dll"));
                }
            }

            if (siblingFrameworkRoot is not null)
            {
                foreach (string cfg in configs)
                {
                    candidates.Add(Path.Combine(siblingFrameworkRoot, "host", "Maguire.Host", "bin", cfg, "net11.0", "Maguire.Host.dll"));
                }
            }

            hostDll = candidates.FirstOrDefault(File.Exists);
            if (hostDll is null)
            {
                throw new FileNotFoundException("Maguire.Host.dll not found; build Maguire.Framework.slnx or set MAGUIRE_EXTERNAL_HOST_DLL before running Platform E2E tests.");
            }
        }

        string ecomCsproj = Path.Combine(platformRoot, "solutions", "Maguire.Platform.Solutions.Ecommerce", "Maguire.Platform.Solutions.Ecommerce.csproj");
        return (platformRoot, hostDll, platformApiDll, ecomCsproj);
    }

    public static async Task<string> PackEcommerceSpiderAsync(
        string hostDll,
        string ecommerceCsproj,
        string outputDir,
        CancellationToken ct)
    {
        string config;
        if (ecommerceCsproj.Contains("Release", StringComparison.OrdinalIgnoreCase) ||
            hostDll.Contains($"{Path.DirectorySeparatorChar}Release{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) ||
            hostDll.Contains("/Release/", StringComparison.OrdinalIgnoreCase))
        {
            config = "Release";
        }
        else if (hostDll.Contains($"{Path.DirectorySeparatorChar}Debug{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) ||
                 hostDll.Contains("/Debug/", StringComparison.OrdinalIgnoreCase))
        {
            config = "Debug";
        }
        else
        {
            config = PreferredConfiguration;
        }

        ProcessStartInfo psi = new("dotnet",
        [
            "exec",
            hostDll,
            "pack",
            "--project", ecommerceCsproj,
            "--configuration", config,
            "--output", outputDir,
        ])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };

        using Process proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start dotnet exec pack process.");
        Task<string> stdoutTask = proc.StandardOutput.ReadToEndAsync(ct);
        Task<string> stderrTask = proc.StandardError.ReadToEndAsync(ct);
        try
        {
            await proc.WaitForExitAsync(ct).WaitAsync(TimeSpan.FromSeconds(45), ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            try
            {
                if (!proc.HasExited)
                {
                    proc.Kill(entireProcessTree: true);
                }
            }
            catch
            {
            }

            if (ex is TimeoutException)
            {
                throw new TimeoutException($"Timed out after 45s waiting for maguire pack on {ecommerceCsproj}.", ex);
            }

            throw;
        }

        string stdout = await stdoutTask.ConfigureAwait(false);
        string stderr = await stderrTask.ConfigureAwait(false);
        Assert.True(proc.ExitCode == 0, $"maguire pack failed (exit={proc.ExitCode}):\n{stdout}\n{stderr}");

        using JsonDocument doc = JsonDocument.Parse(stdout);
        return doc.RootElement.GetProperty("archivePath").GetString()!;
    }

    public static async Task<ProcessHandle> StartHostProcessAsync(
        string hostDll,
        string pgConn,
        string packagesRoot,
        string apiKeysEncoded,
        string allowLoopbackAuthority,
        string secretMasterKeyBase64,
        CancellationToken ct,
        string role = "all",
        string? workerId = null,
        long? incarnation = null)
    {
        int port = AllocateFreeLoopbackPort();
        List<string> args =
        [
            "exec",
            hostDll,
            "serve",
            "--role", role,
            "--storage", "postgres",
            "--connection", pgConn,
            "--packages-root", packagesRoot,
            "--host", "127.0.0.1",
            "--port", port.ToString(CultureInfo.InvariantCulture),
            "--concurrency", "8",
            "--api-keys", apiKeysEncoded,
            "--allow-loopback", allowLoopbackAuthority,
            "--allow-loopback-webhooks",
            "--secret-master-key", secretMasterKeyBase64,
            "--print-ready-json",
        ];

        if (!string.IsNullOrWhiteSpace(workerId))
        {
            args.Add("--worker-id");
            args.Add(workerId);
        }

        if (incarnation.HasValue)
        {
            args.Add("--incarnation");
            args.Add(incarnation.Value.ToString(CultureInfo.InvariantCulture));
        }

        ProcessStartInfo psi = new("dotnet", args)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        psi.Environment["MAGUIRE_SECRET_MASTER_KEY"] = secretMasterKeyBase64;

        return await StartReadyProcessAsync(psi, $"Maguire.Host({role})", ct).ConfigureAwait(false);
    }

    public static async Task<ProcessHandle> StartPlatformApiProcessAsync(
        string platformApiDll,
        string pgConn,
        string runtimeBaseUrl,
        string runtimeApiKey,
        string tokenSigningSecret,
        string webhookSecret,
        string seedUsersJson,
        CancellationToken ct,
        int? fixedPort = null,
        string? processTimeZone = null,
        bool ecommerceEnabled = false)
    {
        int port = fixedPort ?? AllocateFreeLoopbackPort();
        string url = $"http://127.0.0.1:{port.ToString(CultureInfo.InvariantCulture)}";
        ProcessStartInfo psi = new("dotnet",
        [
            "exec",
            platformApiDll,
            "--urls", url,
            "--print-ready-json",
        ])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        psi.Environment["Platform__DbProvider"] = "postgres";
        psi.Environment["Platform__ConnectionString"] = pgConn;
        psi.Environment["Platform__RuntimeBaseUrl"] = runtimeBaseUrl;
        psi.Environment["Platform__RuntimeApiKey"] = runtimeApiKey;
        psi.Environment["Platform__TokenSigningSecret"] = tokenSigningSecret;
        psi.Environment["Platform__WebhookSecret"] = webhookSecret;
        psi.Environment["Platform__SeedUsersJson"] = seedUsersJson;
        psi.Environment["Solutions__Ecommerce__Enabled"] = ecommerceEnabled ? "true" : "false";
        if (!string.IsNullOrWhiteSpace(processTimeZone))
        {
            psi.Environment["TZ"] = processTimeZone;
        }

        return await StartReadyProcessAsync(psi, "Maguire.Platform.Api", ct).ConfigureAwait(false);
    }

    public static async Task<ProcessHandle> StartReadyProcessAsync(
        ProcessStartInfo psi,
        string label,
        CancellationToken ct)
    {
        Process proc = Process.Start(psi) ?? throw new InvalidOperationException($"Failed to start {label}.");
        StringBuilder outLog = new();
        StringBuilder errLog = new();
        Task errPump = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    string? line = await proc.StandardError.ReadLineAsync(CancellationToken.None).ConfigureAwait(false);
                    if (line is null)
                    {
                        break;
                    }

                    lock (errLog)
                    {
                        errLog.AppendLine(line);
                    }
                }
            }
            catch
            {
            }
        }, CancellationToken.None);

        async Task KillAndCleanupAsync()
        {
            try
            {
                if (!proc.HasExited)
                {
                    proc.Kill(entireProcessTree: true);
                    await proc.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                }
            }
            catch
            {
            }

            try
            {
                await errPump.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
            catch
            {
            }

            proc.Dispose();
        }

        string ReadErrors()
        {
            lock (errLog)
            {
                return errLog.ToString();
            }
        }

        string? readyLine = null;
        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(30);
        try
        {
            while (true)
            {
                TimeSpan remaining = deadline - DateTimeOffset.UtcNow;
                if (remaining <= TimeSpan.Zero)
                {
                    throw new TimeoutException($"Timed out after 30s waiting for {label} to emit ready JSON.");
                }

                string? line = await proc.StandardOutput.ReadLineAsync(ct).AsTask().WaitAsync(remaining, ct).ConfigureAwait(false);
                if (line is null)
                {
                    break;
                }

                if (line.TrimStart().StartsWith('{') && line.Contains("\"ready\"", StringComparison.Ordinal))
                {
                    readyLine = line;
                    break;
                }

                outLog.AppendLine(line);
            }

            if (readyLine is null)
            {
                throw new InvalidOperationException($"{label} exited before emitting ready JSON.");
            }

            using JsonDocument doc = JsonDocument.Parse(readyLine);
            string? httpUrl = doc.RootElement.GetProperty("httpUrl").GetString();
            if (string.IsNullOrWhiteSpace(httpUrl))
            {
                throw new InvalidOperationException($"{label} emitted ready JSON with empty 'httpUrl': {readyLine}");
            }

            Task outPump = Task.Run(async () =>
            {
                try
                {
                    while (await proc.StandardOutput.ReadLineAsync(CancellationToken.None).ConfigureAwait(false) is not null)
                    {
                    }
                }
                catch
                {
                }
            }, CancellationToken.None);

            return new ProcessHandle(proc, httpUrl, outPump, errPump);
        }
        catch (TimeoutException ex)
        {
            await KillAndCleanupAsync().ConfigureAwait(false);
            throw new TimeoutException($"{ex.Message}\nStdout:\n{outLog}\nStderr:\n{ReadErrors()}", ex);
        }
        catch (OperationCanceledException)
        {
            await KillAndCleanupAsync().ConfigureAwait(false);
            throw;
        }
        catch (Exception ex)
        {
            await KillAndCleanupAsync().ConfigureAwait(false);
            throw new InvalidOperationException($"{label} failed during startup: {ex.Message}\nStdout:\n{outLog}\nStderr:\n{ReadErrors()}", ex);
        }
    }

    public static int AllocateFreeLoopbackPort()
    {
        using TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    public static async Task<string> CreateEphemeralPgDatabaseAsync(string dbName, CancellationToken ct)
    {
        string baseConn = GetPgConnectionBase();
        await using NpgsqlConnection admin = new(baseConn);
        await admin.OpenAsync(ct).ConfigureAwait(false);
        await using NpgsqlCommand createCmd = new($"CREATE DATABASE \"{dbName}\";", admin);
        await createCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);

        NpgsqlConnectionStringBuilder csb = new(baseConn) { Database = dbName };
        return csb.ConnectionString;
    }

    public static async Task DropEphemeralPgDatabaseAsync(string dbName)
    {
        NpgsqlConnection.ClearAllPools();
        NpgsqlConnectionStringBuilder adminCsb = new(GetPgConnectionBase()) { Pooling = false };
        string adminConn = adminCsb.ConnectionString;
        Exception? lastError = null;
        for (int attempt = 0; attempt < 15; attempt++)
        {
            try
            {
                await using NpgsqlConnection admin = new(adminConn);
                await admin.OpenAsync(CancellationToken.None).ConfigureAwait(false);
                await using NpgsqlCommand dropCmd = new($"DROP DATABASE IF EXISTS \"{dbName}\" WITH (FORCE);", admin);
                await dropCmd.ExecuteNonQueryAsync(CancellationToken.None).ConfigureAwait(false);
                return;
            }
            catch (Exception ex)
            {
                lastError = ex;
                await Task.Delay(150 + (attempt * 100)).ConfigureAwait(false);
            }
        }

        if (lastError is not null)
        {
            Console.Error.WriteLine($"[DropEphemeralPgDatabaseAsync] Failed to drop '{dbName}' after 15 attempts: {lastError.Message}");
        }
    }

    public static async Task<string> LoginAsync(HttpClient client, string username, string password, CancellationToken ct)
    {
        HttpResponseMessage resp = await client.PostAsJsonAsync("/api/platform/v1/auth/login", new { username, password }, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        using JsonDocument doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        return doc.RootElement.GetProperty("accessToken").GetString()!;
    }

    public static async Task<JsonElement> GetJsonAsync(HttpClient client, string path, CancellationToken ct)
    {
        HttpResponseMessage resp = await client.GetAsync(path, ct).ConfigureAwait(false);
        string body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        Assert.True(resp.IsSuccessStatusCode, $"GET {path} failed ({resp.StatusCode}): {body}");
        using JsonDocument doc = JsonDocument.Parse(body);
        return doc.RootElement.Clone();
    }

    public static async Task<HttpResponseMessage> SendSignedWebhookAsync(
        HttpClient client,
        string eventId,
        string eventType,
        string timestamp,
        string signature,
        byte[] body,
        CancellationToken ct)
    {
        using HttpRequestMessage req = new(HttpMethod.Post, "/api/platform/v1/webhooks/maguire")
        {
            Content = new ByteArrayContent(body),
        };
        req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        req.Headers.TryAddWithoutValidation("X-Maguire-Event-Id", eventId);
        req.Headers.TryAddWithoutValidation("X-Maguire-Event-Type", eventType);
        req.Headers.TryAddWithoutValidation("X-Maguire-Timestamp", timestamp);
        req.Headers.TryAddWithoutValidation("X-Maguire-Signature-256", signature);
        return await client.SendAsync(req, ct).ConfigureAwait(false);
    }

    public static string ComputeHmacHex(string secret, string timestampMs, string eventId, byte[] payloadUtf8)
    {
        byte[] key = Encoding.UTF8.GetBytes(secret);
        byte[] prefix = Encoding.UTF8.GetBytes($"{timestampMs}.{eventId}.");
        using IncrementalHash hmac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, key);
        hmac.AppendData(prefix);
        hmac.AppendData(payloadUtf8);
        Span<byte> mac = stackalloc byte[32];
        hmac.GetHashAndReset(mac);
        return Convert.ToHexStringLower(mac);
    }

    public static async Task<long> ExecuteScalarInt64Async(
        NpgsqlConnection conn,
        string sql,
        CancellationToken ct,
        params (string Name, object Value)[] parameters)
    {
        await using NpgsqlCommand cmd = new(sql, conn);
        foreach ((string name, object value) in parameters)
        {
            cmd.Parameters.AddWithValue(name, value);
        }

        object? result = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return Convert.ToInt64(result, CultureInfo.InvariantCulture);
    }

    public static async Task<string?> ExecuteScalarStringAsync(NpgsqlConnection conn, string sql, CancellationToken ct)
    {
        await using NpgsqlCommand cmd = new(sql, conn);
        object? result = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return result is null or DBNull ? null : Convert.ToString(result, CultureInfo.InvariantCulture);
    }

    public static async Task<string> WaitForDeadTaskIdAsync(
        HttpClient client,
        string runId,
        string businessKey,
        TimeSpan timeout,
        CancellationToken ct)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow.Add(timeout);
        while (DateTimeOffset.UtcNow < deadline)
        {
            JsonElement tasksDoc = await GetJsonAsync(client, $"/api/platform/v1/runs/{runId}/tasks?state=Dead&businessKey={Uri.EscapeDataString(businessKey)}", ct).ConfigureAwait(false);
            JsonElement items = tasksDoc.GetProperty("items");
            if (items.GetArrayLength() > 0)
            {
                return items[0].GetProperty("taskId").GetString()!;
            }

            await Task.Delay(150, ct).ConfigureAwait(false);
        }

        JsonElement allTasks = await GetJsonAsync(client, $"/api/platform/v1/runs/{runId}/tasks?limit=50", ct).ConfigureAwait(false);
        JsonElement progress = await GetJsonAsync(client, $"/api/platform/v1/runs/{runId}/progress", ct).ConfigureAwait(false);
        throw new TimeoutException($"Timed out waiting for Dead task '{businessKey}' in run '{runId}'. Progress: {progress.GetRawText()} Tasks: {allTasks.GetRawText()}");
    }

    public static async Task WaitForRunStateAsync(
        HttpClient client,
        string runId,
        string expectedState,
        TimeSpan timeout,
        CancellationToken ct)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow.Add(timeout);
        string? lastState = null;
        while (DateTimeOffset.UtcNow < deadline)
        {
            JsonElement progress = await GetJsonAsync(client, $"/api/platform/v1/runs/{runId}/progress", ct).ConfigureAwait(false);
            lastState = progress.GetProperty("state").GetString();
            if (string.Equals(lastState, expectedState, StringComparison.Ordinal))
            {
                return;
            }

            await Task.Delay(150, ct).ConfigureAwait(false);
        }

        JsonElement allTasks = await GetJsonAsync(client, $"/api/platform/v1/runs/{runId}/tasks?limit=50", ct).ConfigureAwait(false);
        JsonElement finalRunProgress = await GetJsonAsync(client, $"/api/platform/v1/runs/{runId}/progress", ct).ConfigureAwait(false);
        List<string> deadAttempts = [];
        foreach (JsonElement t in allTasks.GetProperty("items").EnumerateArray())
        {
            if (string.Equals(t.GetProperty("state").GetString(), "Dead", StringComparison.Ordinal))
            {
                string tid = t.GetProperty("taskId").GetString()!;
                JsonElement att = await GetJsonAsync(client, $"/api/platform/v1/tasks/{tid}/attempts", ct).ConfigureAwait(false);
                deadAttempts.Add($"{tid}:{att.GetRawText()}");
            }
        }

        throw new TimeoutException($"Timed out waiting for Run '{runId}' to reach '{expectedState}' (last state: '{lastState}'). Progress: {finalRunProgress.GetRawText()} Tasks: {allTasks.GetRawText()} DeadAttempts: {string.Join(" | ", deadAttempts)}");
    }

    public static async Task<RunProgressSnapshot> WaitForDirectHostRunSucceededAsync(
        RemoteMaguireClient client,
        RunId runId,
        TimeSpan timeout,
        CancellationToken ct)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow.Add(timeout);
        RunProgressSnapshot? lastProgress = null;
        while (DateTimeOffset.UtcNow < deadline)
        {
            lastProgress = await client.GetRunProgressAsync(runId, ct).ConfigureAwait(false);
            if (lastProgress is { State: RunState.Succeeded })
            {
                return lastProgress;
            }

            if (lastProgress is { State: RunState.Failed or RunState.Cancelled or RunState.CompletedWithErrors })
            {
                throw new InvalidOperationException(
                    $"Run '{runId}' reached unexpected terminal state '{lastProgress.State}' while waiting for Succeeded " +
                    $"(discovered={lastProgress.Discovered}, succeeded={lastProgress.Succeeded}, dead={lastProgress.Dead}, running={lastProgress.Running}, leased={lastProgress.Leased}, ready={lastProgress.Ready}).");
            }

            await Task.Delay(150, ct).ConfigureAwait(false);
        }

        string details = lastProgress is null
            ? "<null>"
            : $"state={lastProgress.State}, discovered={lastProgress.Discovered}, succeeded={lastProgress.Succeeded}, dead={lastProgress.Dead}, running={lastProgress.Running}, leased={lastProgress.Leased}, ready={lastProgress.Ready}";
        throw new TimeoutException($"Timed out after {timeout.TotalSeconds:F1}s waiting for Run '{runId}' to reach Succeeded. Last progress: {details}");
    }

    public static async Task WaitForProductCountAsync(
        HttpClient client,
        long expectedCount,
        TimeSpan timeout,
        CancellationToken ct)
    {
        await WaitForConditionAsync(async () =>
        {
            JsonElement doc = await GetJsonAsync(client, "/api/platform/v1/ecommerce/products?pageSize=50", ct).ConfigureAwait(false);
            return doc.GetProperty("totalCount").GetInt64() >= expectedCount;
        }, timeout, $"ecommerce_product_snapshot count >= {expectedCount}", ct).ConfigureAwait(false);
    }

    public static async Task WaitForConditionAsync(
        Func<Task<bool>> predicate,
        TimeSpan timeout,
        string description,
        CancellationToken ct)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow.Add(timeout);
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (await predicate().ConfigureAwait(false))
            {
                return;
            }

            await Task.Delay(150, ct).ConfigureAwait(false);
        }

        throw new TimeoutException($"Timed out after {timeout.TotalSeconds:F1}s waiting for condition: {description}");
    }

    internal sealed class ProcessHandle(Process process, string httpUrl, Task outPump, Task errPump) : IAsyncDisposable
    {
        public string HttpUrl { get; } = httpUrl;

        public async ValueTask DisposeAsync()
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                }
            }
            catch
            {
            }

            try
            {
                await Task.WhenAll(outPump, errPump).WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
            catch
            {
            }

            process.Dispose();
        }
    }

    internal sealed class NoopRuntimeControlGateway : IRuntimeControlGateway
    {
        public Task<RuntimeResourcePolicyDto> UpsertResourcePolicyAsync(string scope, string scopeId, int maxConcurrency, double? maxRequestsPerSecond, long? maxBufferedBytes, long? expectedRevision, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RuntimeSpiderVersionDto> InstallSpiderAsync(string sourcePath, bool activate, string? activationMode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<RuntimeSpiderVersionDto>> ListSpidersAsync(string? packageId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RuntimeSpiderOperationsDto> GetSpiderOperationsAsync(string spiderId, string? version, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RuntimeSpiderVersionControlResultDto> ControlSpiderVersionAsync(string spiderId, string version, string action, string? activationMode, string? reason, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RuntimeRunDto> CreateRunAsync(string tenantId, string solutionId, string spiderId, string? spiderVersion, bool sealInput, string? idempotencyKey, IReadOnlyList<RuntimeTaskSubmissionDto>? tasks, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<JsonElement> SubmitRunTasksAsync(string runId, IReadOnlyList<RuntimeTaskSubmissionDto> tasks, bool seal, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RuntimeRunDto?> GetRunAsync(string runId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RuntimeRunProgressDto?> GetRunProgressAsync(string runId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<JsonElement> GetRunTasksAsync(string runId, string? cursor, int limit, string? state, string? businessKey, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<JsonElement> GetRunResultsAsync(string runId, string? cursor, int limit, string? businessKey, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<JsonElement> ControlRunAsync(string runId, string action, string? mode, long? expectedRevision, string? idempotencyKey, CancellationToken ct = default) => throw new NotSupportedException();
        public IAsyncEnumerable<RuntimeSseEventDto> StreamRunEventsAsync(string runId, long? lastEventId, bool once, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<RuntimeTaskAttemptDto>> GetTaskAttemptsAsync(string taskId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RuntimeTaskReplayDto> ReplayTaskAsync(string taskId, string? reason, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<JsonElement> CreatePlanAsync(CreateRuntimePlanRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<JsonElement> PatchPlanAsync(string planId, PatchRuntimePlanRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<JsonElement?> GetPlanAsync(string planId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RuntimeMonitoringOverviewDto> GetMonitoringOverviewAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<JsonElement> DrainWorkerAsync(string workerId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<JsonElement> CreateSubscriptionAsync(string subscriptionId, string tenantId, string kind, string destination, string? secretRef, string? eventTypeFilter, bool isActive, CancellationToken ct = default) => throw new NotSupportedException();
        public Task PutTenantSecretAsync(string tenantId, string secretRef, string secretValue, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<HostCapabilitiesDto> GetCapabilitiesAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RuntimeRunsCatalogPageDto> QueryRunsAsync(string? tenantId = null, string? spiderId = null, string? spiderVersion = null, IReadOnlyList<string>? states = null, string? sourceKind = null, string? planId = null, DateTimeOffset? createdFromUtc = null, DateTimeOffset? createdToUtc = null, string? cursor = null, int limit = 50, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RuntimeRunsSummaryDto> GetRunsSummaryAsync(string? tenantId = null, string? spiderId = null, string? spiderVersion = null, IReadOnlyList<string>? states = null, string? sourceKind = null, string? planId = null, DateTimeOffset? createdFromUtc = null, DateTimeOffset? createdToUtc = null, IReadOnlyList<string>? spiderIds = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RuntimeFailuresCatalogPageDto> QueryFailuresAsync(string mode = "current", string? tenantId = null, string? runId = null, string? spiderId = null, string? businessKey = null, string? eventKind = null, DateTimeOffset? fromUtc = null, DateTimeOffset? toUtc = null, string? cursor = null, int limit = 50, bool includeSummary = true, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RuntimePlansCatalogPageDto> QueryPlansAsync(string? tenantId = null, string? spiderId = null, bool? enabled = null, string? cursor = null, int limit = 50, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RuntimePlanExecutionsPageDto> GetPlanExecutionsAsync(string planId, DateTimeOffset? fromUtc = null, DateTimeOffset? toUtc = null, string? cursor = null, int limit = 50, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RuntimeResourcesSnapshotDto> GetResourcesSnapshotAsync(string? scope = null, string? scopeId = null, string? tenantId = null, string? workerId = null, string? runId = null, string? stage = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RuntimeWorkerActivityResponseDto?> GetWorkerActivityAsync(string workerId, string? stage = null, string? spiderId = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RuntimeRunWorkersResponseDto> GetRunWorkersAsync(string runId, string? stage = null, string? spiderId = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RuntimeRunAssetsPageDto> GetRunAssetsAsync(string runId, string? cursor = null, int limit = 50, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RuntimeAssetContentHandle?> OpenRunAssetContentAsync(string runId, long referenceId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RuntimeSpiderVersionDto> UploadSpiderPackageAsync(Stream packageStream, string fileName, bool activate = false, string? activationMode = null, CancellationToken ct = default) => throw new NotSupportedException();
    }
}
