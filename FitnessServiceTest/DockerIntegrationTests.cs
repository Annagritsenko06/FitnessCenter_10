using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace FitnessServiceTest;

[CollectionDefinition("Docker integration", DisableParallelization = true)]
public sealed class DockerIntegrationCollection
{
    public const string Name = "Docker integration";
}

[Collection(DockerIntegrationCollection.Name)]
public sealed class DockerIntegrationTests
{
    private static readonly Uri BaseAddress = new(
        Environment.GetEnvironmentVariable("FITNESSCENTER_API_URL") ?? "http://127.0.0.1:5000");

    [DockerIntegrationFact]
    [Trait("Category", "Docker")]
    public async Task TrainersEndpoint_ReadsFromPostgres()
    {
        using var client = CreateClient();
        using var response = await client.GetAsync("/api/trainers");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.NotEmpty(document.RootElement.EnumerateArray());
    }

    [DockerIntegrationFact]
    [Trait("Category", "Docker")]
    public async Task Registration_RejectsInvalidClientRequest()
    {
        using var client = CreateClient();
        using var response = await client.PostAsJsonAsync(
            "/api/client/register",
            new { fullName = " ", email = "invalid-request@example.com", phone = "" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.False(document.RootElement.GetProperty("success").GetBoolean());
        Assert.False(string.IsNullOrWhiteSpace(document.RootElement.GetProperty("message").GetString()));
    }

    [DockerIntegrationFact]
    [Trait("Category", "Docker")]
    public async Task DatabaseRecovery_RestoresRequestsAndPreservesSavedClients()
    {
        using var client = CreateClient();
        var email = $"docker-recovery-{Guid.NewGuid():N}@example.com";
        using var registration = await client.PostAsJsonAsync(
            "/api/client/register",
            new { fullName = "Docker recovery test", email, phone = "" });
        Assert.Equal(HttpStatusCode.OK, registration.StatusCode);

        HttpStatusCode outageStatus;
        try
        {
            RunCompose("stop", "db");
            using var response = await client.GetAsync("/api/trainers");
            outageStatus = response.StatusCode;
        }
        finally
        {
            RunCompose("start", "db");
        }

        Assert.Equal(HttpStatusCode.ServiceUnavailable, outageStatus);
        Assert.True(
            await WaitForServerAsync(client, TimeSpan.FromSeconds(60)),
            "Сервер не восстановил подключение после повторного запуска PostgreSQL.");

        using var clientsResponse = await client.GetAsync("/api/clients");
        Assert.Equal(HttpStatusCode.OK, clientsResponse.StatusCode);
        using var clientsDocument = JsonDocument.Parse(await clientsResponse.Content.ReadAsStringAsync());
        Assert.Contains(
            clientsDocument.RootElement.EnumerateArray(),
            item => item.GetProperty("email").GetString() == email);
    }

    [DockerIntegrationFact]
    [Trait("Category", "Docker")]
    public async Task TrainersEndpoint_HandlesConcurrentLoad()
    {
        const int requestCount = 50;
        using var client = CreateClient();
        var stopwatch = Stopwatch.StartNew();

        var responses = await Task.WhenAll(
            Enumerable.Range(0, requestCount)
                .Select(_ => client.GetAsync("/api/trainers")));
        stopwatch.Stop();

        try
        {
            Assert.All(responses, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
            Assert.True(
                stopwatch.Elapsed < TimeSpan.FromSeconds(30),
                $"{requestCount} запросов заняли {stopwatch.Elapsed} (лимит: 30 секунд).");
            Console.WriteLine(
                $"Docker load check: {requestCount} запросов за {stopwatch.Elapsed.TotalMilliseconds:F0} мс.");
        }
        finally
        {
            foreach (var response in responses)
            {
                response.Dispose();
            }
        }
    }

    private static HttpClient CreateClient()
    {
        Console.WriteLine($"Docker integration API: {BaseAddress}");
        return new HttpClient(new SocketsHttpHandler { UseProxy = false })
        {
            BaseAddress = BaseAddress,
            Timeout = TimeSpan.FromSeconds(20)
        };
    }

    private static async Task<bool> WaitForServerAsync(HttpClient client, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                using var response = await client.GetAsync("/api/trainers");
                if (response.IsSuccessStatusCode)
                {
                    return true;
                }
            }
            catch (Exception exception) when (
                exception is HttpRequestException or TaskCanceledException)
            {
            }

            await Task.Delay(TimeSpan.FromSeconds(1));
        }

        return false;
    }

    private static void RunCompose(params string[] arguments)
    {
        var projectDirectory = FindProjectDirectory();
        var startInfo = new ProcessStartInfo("docker")
        {
            WorkingDirectory = projectDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add("compose");
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Не удалось запустить Docker Compose.");
        var standardOutput = process.StandardOutput.ReadToEndAsync();
        var standardError = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(30_000))
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException($"Команда docker compose {string.Join(' ', arguments)} не завершилась.");
        }

        Task.WaitAll(standardOutput, standardError);
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"Команда docker compose {string.Join(' ', arguments)} завершилась с ошибкой: " +
                standardError.Result + standardOutput.Result);
        }
    }

    private static string FindProjectDirectory()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory);
             directory is not null;
             directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "compose.yaml")))
            {
                return directory.FullName;
            }
        }

        throw new DirectoryNotFoundException("Не найден compose.yaml для интеграционных проверок.");
    }
}

public sealed class DockerIntegrationFactAttribute : FactAttribute
{
    public DockerIntegrationFactAttribute()
    {
        if (!string.Equals(
                Environment.GetEnvironmentVariable("FITNESSCENTER_RUN_DOCKER_TESTS"),
                "1",
                StringComparison.Ordinal))
        {
            Skip = "Для запуска поднимите Docker Compose и задайте FITNESSCENTER_RUN_DOCKER_TESTS=1.";
        }
    }
}
