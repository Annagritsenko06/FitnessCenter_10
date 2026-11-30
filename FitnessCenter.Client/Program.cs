using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Net.Http.Json;

class Program
{
    static readonly HttpClient httpClient = new HttpClient();
    static readonly string baseUrl =
        (Environment.GetEnvironmentVariable("FITNESSCENTER_API_URL") ?? "http://localhost:8080").TrimEnd('/');
    static readonly TimeSpan clockOffset = TimeSpan.FromSeconds(7); 
     // static readonly TimeSpan clockOffset = TimeSpan.FromSeconds(-5); 

    static DateTime LocalTime => DateTime.UtcNow + clockOffset;
    static TimeSpan? clockCorrection = null; 
    static async Task Main()
    {
        if (OperatingSystem.IsWindows())
        {
            Console.Title = "Фитнес-центр - Клиент";
        }

        while (true)
        {
            Console.Clear();
            Console.ForegroundColor = ConsoleColor.Cyan;
            Console.WriteLine("        ФИТНЕС-ЦЕНТР          ");
            Console.ResetColor();
            Console.WriteLine();
            Console.WriteLine("1. Зарегистрировать клиента");
            Console.WriteLine("2. Записаться на тренировку");
            Console.WriteLine("3. Отменить тренировку");
            Console.WriteLine("4. Купить абонемент");
            Console.WriteLine("5. Показать всех клиентов");
            Console.WriteLine("6. Показать локальное время");
            Console.WriteLine("7. Синхронизировать время с сервером");
            Console.WriteLine("8. Конкурентная запись двух клиентов");
            Console.WriteLine("9. Показать состояние общего ресурса");
            Console.WriteLine("10. Имитировать отказ Primary");
            Console.WriteLine("11. Восстановить и синхронизировать Primary");
            Console.WriteLine("12. Синхронизировать Primary с Replica");
            Console.WriteLine("13. Имитировать отказ Replica");
            Console.WriteLine("14. Восстановить и синхронизировать Replica");
            Console.WriteLine("15. Показать события и доставку Pub/Sub");
            Console.WriteLine("16. Зарегистрировать AnalyticsService");
            Console.WriteLine("17. Отключить ScheduleService");
            Console.WriteLine("18. Восстановить ScheduleService");
            Console.WriteLine("19. Имитировать отказ Broker1");
            Console.WriteLine("20. Восстановить Broker1 и повторить доставку");
            Console.WriteLine("21. Показать узлы и состояние консенсуса");
            Console.WriteLine("22. Запустить выбор лидера");
            Console.WriteLine("23. Имитировать отказ узла");
            Console.WriteLine("24. Восстановить узел");
            Console.WriteLine("25. Установить голос узла YES/NO");
            Console.WriteLine("26. Предложить статус тренировки");
            Console.WriteLine("27. Показать журнал консенсуса");
            Console.WriteLine("28. Выход");
            Console.WriteLine();
            Console.Write("Выберите операцию: ");

            var choice = Console.ReadLine();

            switch (choice)
            {
                case "1": await RegisterClient(); break;
                case "2": await BookTraining(); break;
                case "3": await CancelTraining(); break;
                case "4": await BuyMembership(); break;
                case "5": await ShowClients(); break;
                case "6": ShowLocalTime(); break;
                case "7": await SyncTime(); break;
                case "8": await RunConcurrentBookings(); break;
                case "9": await ShowResource(); break;
                case "10": await ReplicationAction("/api/replication/primary/fail"); break;
                case "11": await ReplicationAction("/api/replication/primary/recover"); break;
                case "12": await ReplicationAction("/api/replication/synchronize"); break;
                case "13": await ReplicationAction("/api/replication/replica/fail"); break;
                case "14": await ReplicationAction("/api/replication/replica/recover"); break;
                case "15": await ShowEvents(); break;
                case "16": await ReplicationAction("/api/events/subscribers/analytics/register"); break;
                case "17": await ReplicationAction("/api/events/subscribers/ScheduleService/fail"); break;
                case "18": await ReplicationAction("/api/events/subscribers/ScheduleService/recover"); break;
                case "19": await ReplicationAction("/api/events/brokers/Broker1/fail"); break;
                case "20": await ReplicationAction("/api/events/brokers/Broker1/recover"); break;
                case "21": await ShowConsensusData("/api/consensus/nodes", "СОСТОЯНИЕ УЗЛОВ"); break;
                case "22": await ConsensusAction("/api/consensus/election"); break;
                case "23": await ChangeConsensusNodeAvailability(available: false); break;
                case "24": await ChangeConsensusNodeAvailability(available: true); break;
                case "25": await SetConsensusVote(); break;
                case "26": await ProposeTrainingStatus(); break;
                case "27": await ShowConsensusData("/api/consensus/journal", "ЖУРНАЛ КОНСЕНСУСА"); break;
                case "28": return;
                default:
                    Console.WriteLine("Неверный выбор. Нажмите Enter...");
                    Console.ReadLine();
                    break;
            }
        }
    }

    static async Task ShowConsensusData(string endpoint, string title)
    {
        Console.Clear();
        Console.WriteLine(title);
        try
        {
            using var response = await httpClient.GetAsync($"{baseUrl}{endpoint}");
            await DisplayConsensusResponse(response);
        }
        catch (Exception ex)
        {
            ShowError($"Не удалось получить данные консенсуса: {ex.Message}");
            return;
        }

        Console.WriteLine("\nНажмите Enter...");
        Console.ReadLine();
    }

    static async Task ChangeConsensusNodeAvailability(bool available)
    {
        Console.Clear();
        Console.Write($"ID узла (1-5) для {(available ? "восстановления" : "отказа")}: ");
        if (!int.TryParse(Console.ReadLine(), out var nodeId))
        {
            ShowError("Некорректный ID узла");
            return;
        }

        await ConsensusAction($"/api/consensus/nodes/{nodeId}/{(available ? "recover" : "fail")}");
    }

    static async Task SetConsensusVote()
    {
        Console.Clear();
        Console.Write("ID доступного узла (1-5): ");
        if (!int.TryParse(Console.ReadLine(), out var nodeId))
        {
            ShowError("Некорректный ID узла");
            return;
        }

        Console.Write("Голос (YES/NO): ");
        var vote = Console.ReadLine();
        if (!string.Equals(vote, "YES", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(vote, "NO", StringComparison.OrdinalIgnoreCase))
        {
            ShowError("Введите YES или NO");
            return;
        }

        var yes = string.Equals(vote, "YES", StringComparison.OrdinalIgnoreCase);
        await ConsensusAction($"/api/consensus/nodes/{nodeId}/vote", new { yes });
    }

    static async Task ProposeTrainingStatus()
    {
        Console.Clear();
        Console.Write("Предлагаемый TrainingStatus (Scheduled/Completed/Cancelled): ");
        var status = Console.ReadLine();
        if (status is not ("Scheduled" or "Completed" or "Cancelled"))
        {
            ShowError("Допустимые статусы: Scheduled, Completed, Cancelled");
            return;
        }

        await ConsensusAction("/api/consensus/proposals", new { value = $"TrainingStatus={status}" });
    }

    static async Task ConsensusAction(string endpoint, object? body = null)
    {
        Console.Clear();
        try
        {
            using var response = body is null
                ? await httpClient.PostAsync($"{baseUrl}{endpoint}", null)
                : await httpClient.PostAsJsonAsync($"{baseUrl}{endpoint}", body);
            await DisplayConsensusResponse(response);
        }
        catch (Exception ex)
        {
            ShowError($"Не удалось выполнить операцию консенсуса: {ex.Message}");
            return;
        }

        Console.WriteLine("\nНажмите Enter...");
        Console.ReadLine();
    }

    static async Task DisplayConsensusResponse(HttpResponseMessage response)
    {
        var json = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
        {
            Console.WriteLine($"Ошибка HTTP {(int)response.StatusCode}: {json}");
            return;
        }

        using var document = JsonDocument.Parse(json);
        Console.WriteLine(JsonSerializer.Serialize(
            document.RootElement,
            new JsonSerializerOptions { WriteIndented = true }));
    }

    static void ShowLocalTime()
    {
        Console.Clear();
        Console.WriteLine("ЛОКАЛЬНОЕ ВРЕМЯ КЛИЕНТА");
        Console.WriteLine($"Local time:   {LocalTime:HH:mm:ss.fff}");
        Console.WriteLine($"Offset:       {clockOffset.TotalSeconds:+0;-0;0} sec");
        if (clockCorrection.HasValue)
            Console.WriteLine($"Corrected:    {(LocalTime + clockCorrection.Value):HH:mm:ss.fff}");
        Console.WriteLine("\nНажмите Enter...");
        Console.ReadLine();
    }

    static async Task SyncTime()
    {
        Console.Clear();
        Console.WriteLine("СИНХРОНИЗАЦИЯ ВРЕМЕНИ");

        try
        {
            var requestTime = DateTime.UtcNow;

            var response = await httpClient.GetAsync($"{baseUrl}/api/time");
            var json = await response.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            var serverTime = doc.RootElement.GetProperty("serverTime").GetDateTime();

            var responseTime = DateTime.UtcNow;
            var rtt = responseTime - requestTime;
            var networkDelay = rtt / 2;

            var estimatedServerAtRequest = serverTime - networkDelay;

            var offset = estimatedServerAtRequest - LocalTime;
            clockCorrection = offset;

            Console.WriteLine($"Local time:                {LocalTime:HH:mm:ss.fff}");
            Console.WriteLine($"Server time:               {serverTime:HH:mm:ss.fff}");
            Console.WriteLine($"Request time (UTC):        {requestTime:HH:mm:ss.fff}");
            Console.WriteLine($"Response time (UTC):       {responseTime:HH:mm:ss.fff}");
            Console.WriteLine($"RTT:                       {rtt.TotalMilliseconds:F1} ms");
            Console.WriteLine($"Estimated network delay:   {networkDelay.TotalMilliseconds:F1} ms");
            Console.WriteLine($"Calculated offset:         {offset.TotalSeconds:+0.000;-0.000;0.000} sec");
            Console.WriteLine($"Corrected time:            {(LocalTime + offset):HH:mm:ss.fff}");
        }
        catch (Exception ex)
        {
            ShowError($"Ошибка синхронизации: {ex.Message}");
        }

        Console.WriteLine("\nНажмите Enter...");
        Console.ReadLine();
    }
    static async Task RegisterClient()
    {
        Console.Clear();
        Console.WriteLine("РЕГИСТРАЦИЯ КЛИЕНТА");
        Console.Write("ФИО: ");
        var name = Console.ReadLine() ?? "Неизвестный";
        Console.Write("Email: ");
        var email = Console.ReadLine() ?? "";
        Console.Write("Телефон: ");
        var phone = Console.ReadLine() ?? "";

        var client = new { FullName = name, Email = email, Phone = phone };
        await SendPostRequest("/api/client/register", client, "Клиент зарегистрирован");
    }

    static async Task BookTraining()
    {
        Console.Clear();
        Console.WriteLine("ЗАПИСЬ НА ТРЕНИРОВКУ");
       
        Console.Write("ID клиента: ");
        if (!int.TryParse(Console.ReadLine(), out int clientId))
        {
            Console.WriteLine(" Некорректный ID клиента");
            Console.ReadKey();
            return;
        }
        Console.Write("ID тренера (1-Анна Йога, 2-Петр Силовой): ");
        if (!int.TryParse(Console.ReadLine(), out int trainerId))
        {
            Console.WriteLine(" Некорректный ID тренера");
            Console.ReadKey();
            return;
        }
        Console.Write("Дата и время (гггг-мм-дд чч:мм): ");
        if (!DateTime.TryParse(Console.ReadLine(), out DateTime dateTime))
        {
            Console.WriteLine(" Некорректная дата");
            Console.ReadKey();
            return;
        }
        Console.Write("Длительность (30 или 60 мин): ");
        if (!int.TryParse(Console.ReadLine(), out int duration))
        {
            Console.WriteLine(" Некорректная длительность");
            Console.ReadKey();
            return;
        }

        var data = new { clientId, trainerId, dateTime, duration };
        await SendPostRequest("/api/training/book", data, "Тренировка забронирована");
    }

    static async Task CancelTraining()
    {
        Console.Clear();
        Console.WriteLine(" ОТМЕНА ТРЕНИРОВКИ");
        Console.Write("ID тренировки: ");
        if (!int.TryParse(Console.ReadLine(), out int id))
        {
            Console.WriteLine(" Некорректный ID тренировки");
            Console.ReadKey();
            return;
        }

        try
        {
            var response = await httpClient.DeleteAsync($"{baseUrl}/api/training/{id}");
            var json = await response.Content.ReadAsStringAsync();
            var result = JsonSerializer.Deserialize<ApiResponse>(json);
            ShowResult(result);
        }
        catch
        {
            ShowError("Сервер недоступен");
        }
    }

    static async Task BuyMembership()
    {
        Console.Clear();
        Console.WriteLine(" ПОКУПКА АБОНЕМЕНТА ");
        Console.Write("ID клиента: ");
        if (!int.TryParse(Console.ReadLine(), out int clientId))
        {
            Console.WriteLine(" Некорректный ID клиента");
            Console.ReadKey();
            return;
        }
        Console.Write("Тип абонемента (Monthly/Yearly): ");
        var type = Console.ReadLine() ?? "Monthly";
        Console.Write("Цена (100 - Monthly, 300 - Yearly): ");
        if (!decimal.TryParse(Console.ReadLine(), out decimal price))
        {
            Console.WriteLine(" Некорректная цена");
            Console.ReadKey();
            return;
        }
        var data = new { clientId, type, price};
        await SendPostRequest("/api/membership/buy", data, "Абонемент приобретен");
    }

    static async Task ShowResource()
    {
        Console.Clear();
        try
        {
            var response = await httpClient.GetAsync($"{baseUrl}/api/resource");
            var json = await response.Content.ReadAsStringAsync();
            using var document = JsonDocument.Parse(json);
            if (!response.IsSuccessStatusCode)
            {
                ShowError(document.RootElement.TryGetProperty("detail", out var detail)
                    ? detail.GetString() ?? "Не удалось получить состояние ресурса"
                    : "Не удалось получить состояние ресурса");
                return;
            }

            var resource = document.RootElement;
            Console.WriteLine($"Доступно мест: {resource.GetProperty("availablePlaces").GetInt32()}");
            Console.WriteLine($"Активный экземпляр: {resource.GetProperty("activeInstance").GetString()}");
            Console.WriteLine($"Primary: {resource.GetProperty("primaryStatus").GetString()} " +
                $"({resource.GetProperty("primaryPlaces").GetInt32()} мест)");
            Console.WriteLine($"Replica: {resource.GetProperty("replicaStatus").GetString()} " +
                $"({resource.GetProperty("replicaPlaces").GetInt32()} мест)");
            var primaryTrainings = resource.GetProperty("primaryTrainings");
            var replicaTrainings = resource.GetProperty("replicaTrainings");
            if (primaryTrainings.ValueKind != JsonValueKind.Null &&
                replicaTrainings.ValueKind != JsonValueKind.Null)
            {
                Console.WriteLine($"Строки trainings (Primary): {JsonSerializer.Serialize(primaryTrainings)}");
                Console.WriteLine($"Строки replica_trainings (Replica): {JsonSerializer.Serialize(replicaTrainings)}");
            }
            else
            {
                Console.WriteLine("Содержимое копий скрыто: копии недоступны или не синхронизированы.");
            }
            Console.WriteLine($"Копии совпадают: {resource.GetProperty("synchronized").GetBoolean()}");
        }
        catch (Exception ex)
        {
            ShowError($"Не удалось получить состояние ресурса: {ex.Message}");
            return;
        }

        Console.WriteLine("\nНажмите Enter...");
        Console.ReadLine();
    }

    static async Task ShowEvents()
    {
        Console.Clear();
        Console.WriteLine("ЖУРНАЛ PUB/SUB");

        try
        {
            using var response = await httpClient.GetAsync($"{baseUrl}/api/events");
            var json = await response.Content.ReadAsStringAsync();
            if (!response.IsSuccessStatusCode)
            {
                ShowError($"Не удалось получить журнал: {json}");
                return;
            }

            using var document = JsonDocument.Parse(json);
            Console.WriteLine(JsonSerializer.Serialize(
                document.RootElement,
                new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex)
        {
            ShowError($"Не удалось получить журнал Pub/Sub: {ex.Message}");
            return;
        }

        Console.WriteLine("\nНажмите Enter...");
        Console.ReadLine();
    }

    static async Task ReplicationAction(string endpoint)
    {
        Console.Clear();
        try
        {
            using var response = await httpClient.PostAsync($"{baseUrl}{endpoint}", null);
            var json = await response.Content.ReadAsStringAsync();
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var message = root.TryGetProperty("message", out var value)
                ? value.GetString() ?? "Операция выполнена"
                : root.TryGetProperty("detail", out var detail)
                    ? detail.GetString() ?? "Не удалось выполнить операцию"
                    : "Не удалось выполнить операцию";

            Console.WriteLine(response.IsSuccessStatusCode ? message : $"Ошибка: {message}");
            if (response.IsSuccessStatusCode)
            {
                Console.WriteLine($"Результат: {(root.TryGetProperty("success", out var success) && success.GetBoolean() ? "SUCCESS" : "OK")}");
            }
        }
        catch (Exception ex)
        {
            ShowError($"Не удалось выполнить операцию репликации: {ex.Message}");
            return;
        }

        Console.WriteLine("\nНажмите Enter...");
        Console.ReadLine();
    }

    static async Task RunConcurrentBookings()
    {
        Console.Clear();
        Console.WriteLine("КОНКУРЕНТНОЕ БРОНИРОВАНИЕ (два запроса одновременно)");
        Console.Write("ID первого клиента: ");
        if (!int.TryParse(Console.ReadLine(), out var firstClientId))
        {
            ShowError("Некорректный ID клиента");
            return;
        }
        Console.Write("ID второго клиента: ");
        if (!int.TryParse(Console.ReadLine(), out var secondClientId))
        {
            ShowError("Некорректный ID клиента");
            return;
        }
        Console.Write("ID тренера (1-Анна, 2-Петр): ");
        if (!int.TryParse(Console.ReadLine(), out var trainerId))
        {
            ShowError("Некорректный ID тренера");
            return;
        }
        Console.Write("Дата и время (гггг-мм-дд чч:мм): ");
        if (!DateTime.TryParse(Console.ReadLine(), out var dateTime))
        {
            ShowError("Некорректная дата");
            return;
        }
        Console.Write("Длительность (30 или 60 мин): ");
        if (!int.TryParse(Console.ReadLine(), out var duration))
        {
            ShowError("Некорректная длительность");
            return;
        }

        try
        {
            var firstRequest = httpClient.PostAsJsonAsync($"{baseUrl}/api/training/book", new
            {
                clientId = firstClientId, trainerId, dateTime, duration
            });
            var secondRequest = httpClient.PostAsJsonAsync($"{baseUrl}/api/training/book", new
            {
                clientId = secondClientId, trainerId, dateTime, duration
            });
            var responses = await Task.WhenAll(firstRequest, secondRequest);
            for (var index = 0; index < responses.Length; index++)
            {
                var responseJson = await responses[index].Content.ReadAsStringAsync();
                var result = JsonSerializer.Deserialize<ApiResponse>(responseJson);
                Console.WriteLine($"Клиент {index + 1}: {(responses[index].IsSuccessStatusCode ? "SUCCESS" : "FAIL")} - {result?.Message}");
            }
        }
        catch (Exception ex)
        {
            ShowError($"Сервер недоступен: {ex.Message}");
            return;
        }

        Console.WriteLine("\nНажмите Enter...");
        Console.ReadLine();
    }

    static async Task ShowClients()
    {
        Console.Clear();
        Console.WriteLine("СПИСОК КЛИЕНТОВ");

        try
        {
            var response = await httpClient.GetAsync($"{baseUrl}/api/clients");
            var json = await response.Content.ReadAsStringAsync();
            var clients = JsonSerializer.Deserialize<List<ClientDto>>(json);

            if (clients == null || clients.Count == 0)
            {
                Console.WriteLine("Нет зарегистрированных клиентов");
            }
            else
            {
                foreach (var client in clients)
                {
                    Console.WriteLine($"ID: {client.Id}, ФИО: {client.FullName}, Email: {client.Email}");
                }
            }
        }
        catch (Exception ex)
        {
            ShowError($"Сервер недоступен: {ex.Message}");
        }

        Console.WriteLine("\nНажмите Enter для продолжения...");
        Console.ReadLine();
    }

    static async Task SendPostRequest(string url, object data, string successMessage)
    {
        try
        {
            var json = JsonSerializer.Serialize(data);
            var content = new StringContent(json, Encoding.UTF8, "application/json");

            var response = await httpClient.PostAsync($"{baseUrl}{url}", content);
            var responseJson = await response.Content.ReadAsStringAsync();
            var result = JsonSerializer.Deserialize<ApiResponse>(responseJson);
            ShowResult(result);
        }
        catch (Exception ex)
        {
            ShowError($"Сервер недоступен. Ошибка: {ex.Message}");
        }
    }

    static void ShowResult(ApiResponse result)
    {
        Console.WriteLine();
        if (result != null && result.Success)
        {
            Console.ForegroundColor = ConsoleColor.Green;
            Console.WriteLine($" {result.Message}");
            if (result.Data != null)
            {
                Console.ForegroundColor = ConsoleColor.Cyan;
                Console.WriteLine($" Данные: {JsonSerializer.Serialize(result.Data)}");
            }
        }
        else
        {
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine($" {result?.Message ?? "Неизвестная ошибка"}");
        }
        Console.ResetColor();
        Console.WriteLine("\nНажмите Enter для продолжения...");
        Console.ReadLine();
    }

    static void ShowError(string message)
    {
        Console.ForegroundColor = ConsoleColor.Red;
        Console.WriteLine($" {message}");
        Console.ResetColor();
        Console.WriteLine("\nНажмите Enter для продолжения...");
        Console.ReadLine();
    }
}


public class ApiResponse
{
    [JsonPropertyName("success")]
    public bool Success { get; set; }

    [JsonPropertyName("message")]
    public string Message { get; set; } = string.Empty;

    [JsonPropertyName("data")]
    public object? Data { get; set; }
}

public class ClientDto
{
    [JsonPropertyName("id")]
    public int Id { get; set; }

    [JsonPropertyName("fullName")]
    public string FullName { get; set; } = string.Empty;

    [JsonPropertyName("email")]
    public string Email { get; set; } = string.Empty;

    [JsonPropertyName("phone")]
    public string Phone { get; set; } = string.Empty;
}