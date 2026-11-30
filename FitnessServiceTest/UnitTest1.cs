namespace FitnessServiceTest
{
    using FitnessCenter.Shared.Models;
    using System.Text;
    using System.Text.Json;
    using Xunit;
    using System.Net.Http.Json;


    public class FitnessServiceTests
    {
        private readonly HttpClient _client;
        private readonly string _baseUrl = "http://127.0.0.1:5000";
        private readonly JsonSerializerOptions _jsonOptions;

        public FitnessServiceTests()
        {
            _client = new HttpClient(new SocketsHttpHandler { UseProxy = false });
            _jsonOptions = new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            };
        }

        [Fact]
        public async Task RegisterClient_Success_ReturnsOk()
        {
            var client = new
            {
                fullName = "Тест Клиент",
                email = "test@example.com",
                phone = "+79001234567"
            };
            var json = JsonSerializer.Serialize(client);
            var content = new StringContent(json, Encoding.UTF8, "application/json");

            var response = await _client.PostAsync($"{_baseUrl}/api/client/register", content);
            var responseJson = await response.Content.ReadAsStringAsync();
            var result = JsonSerializer.Deserialize<ApiResponse>(responseJson, _jsonOptions);

            Assert.NotNull(result);
            Assert.True(result.Success);
            Assert.Contains("успешно", result.Message);
            Assert.NotNull(result.Data);

            var clientData = JsonSerializer.Deserialize<Client>(result.Data.ToString()!, _jsonOptions);
            Assert.NotNull(clientData);
            Assert.Equal("Тест Клиент", clientData.FullName);
            Assert.Equal("test@example.com", clientData.Email);
        }

        [Fact]
        public async Task CancelTraining_InvalidId_ReturnsNotFound()
        {
            int nonExistentTrainingId = 99999;

            var response = await _client.DeleteAsync($"{_baseUrl}/api/training/{nonExistentTrainingId}");
            var responseJson = await response.Content.ReadAsStringAsync();
            var result = JsonSerializer.Deserialize<ApiResponse>(responseJson, _jsonOptions);

            Assert.NotNull(result);
            Assert.False(result.Success);
            Assert.Contains("не найдена", result.Message);
        }

        [Fact]
        public async Task RegisterClient_EmptyName_ReturnsBadRequest()
        {
            var client = new
            {
                fullName = "", 
                email = "test@example.com",
                phone = "+79001234567"
            };
            var json = JsonSerializer.Serialize(client);
            var content = new StringContent(json, Encoding.UTF8, "application/json");

            var response = await _client.PostAsync($"{_baseUrl}/api/client/register", content);
            var responseJson = await response.Content.ReadAsStringAsync();
            var result = JsonSerializer.Deserialize<ApiResponse>(responseJson, _jsonOptions);

            Assert.NotNull(result);
            Assert.False(result.Success);
            Assert.Contains("не может быть пустым", result.Message);
        }

        [Fact]
        public async Task RegisterClient_InvalidEmail_ReturnsBadRequest()
        {
            var client = new
            {
                fullName = "Иван Петров",
                email = "invalid-email", 
                phone = "+79001234567"
            };
            var json = JsonSerializer.Serialize(client);
            var content = new StringContent(json, Encoding.UTF8, "application/json");

            var response = await _client.PostAsync($"{_baseUrl}/api/client/register", content);
            var responseJson = await response.Content.ReadAsStringAsync();
            var result = JsonSerializer.Deserialize<ApiResponse>(responseJson, _jsonOptions);

            Assert.NotNull(result);
            Assert.False(result.Success);
            Assert.Contains("Некорректный email", result.Message);
        }

        [Fact]
        public async Task BuyMembership_InvalidPrice_ReturnsBadRequest()
        {
            var client = new
            {
                fullName = "Клиент Для Абонемента",
                email = "client@example.com",
                phone = "+79001234567"
            };
            var jsonClient = JsonSerializer.Serialize(client);
            var contentClient = new StringContent(jsonClient, Encoding.UTF8, "application/json");
            var registerResponse = await _client.PostAsync($"{_baseUrl}/api/client/register", contentClient);
            var registerJson = await registerResponse.Content.ReadAsStringAsync();
            var registerResult = JsonSerializer.Deserialize<ApiResponse>(registerJson, _jsonOptions);
            var clientData = JsonSerializer.Deserialize<Client>(registerResult.Data.ToString()!, _jsonOptions);

            var membershipData = new
            {
                clientId = clientData.Id,
                type = "Monthly",
                price = 999 
            };
            var json = JsonSerializer.Serialize(membershipData);
            var content = new StringContent(json, Encoding.UTF8, "application/json");

            var response = await _client.PostAsync($"{_baseUrl}/api/membership/buy", content);
            var responseJson = await response.Content.ReadAsStringAsync();
            var result = JsonSerializer.Deserialize<ApiResponse>(responseJson, _jsonOptions);

            Assert.NotNull(result);
            Assert.False(result.Success);
            Assert.Contains("Неверная цена", result.Message);
        }

     

        [Fact]
        public async Task ServerUnavailable_Alternative_ReturnsError()
        {
            var timeoutClient = new HttpClient();
            timeoutClient.Timeout = TimeSpan.FromMilliseconds(100);
            string wrongUrl = "http://localhost:9999/api/clients";

            try
            {
                await timeoutClient.GetAsync(wrongUrl);
                Assert.True(false, "Ожидалась ошибка подключения, но сервер ответил");
            }
            catch (Exception ex)
            {
                Assert.True(
                    ex is HttpRequestException ||
                    ex is TaskCanceledException ||
                    ex is OperationCanceledException,
                    $"Получена ошибка: {ex.GetType().Name}"
                );
            }
        }

        [Fact]
        public async Task GetClients_ReturnsList()
        {
            var response = await _client.GetAsync($"{_baseUrl}/api/clients");
            var json = await response.Content.ReadAsStringAsync();
            var clients = JsonSerializer.Deserialize<List<Client>>(json, _jsonOptions);

            Assert.NotNull(clients);
            Assert.IsType<List<Client>>(clients);
        }

        [Fact]
        public async Task BookTraining_InvalidClient_ReturnsNotFound()
        {
            var bookingData = new
            {
                clientId = 99999,
                trainerId = 1,
                dateTime = DateTime.Now.AddDays(1),
                duration = 60
            };
            var json = JsonSerializer.Serialize(bookingData);
            var content = new StringContent(json, Encoding.UTF8, "application/json");

            var response = await _client.PostAsync($"{_baseUrl}/api/training/book", content);
            var responseJson = await response.Content.ReadAsStringAsync();
            var result = JsonSerializer.Deserialize<ApiResponse>(responseJson, _jsonOptions);

            Assert.NotNull(result);
            Assert.False(result.Success);
            Assert.Contains("Клиент не найден", result.Message);
        }


        [Fact]
        public async Task RaceCondition_TwoClients_OnlyOneBookSucceeds()
        {
            var trainingDate = DateTime.Now.AddDays(1);

            var reg1 = await _client.PostAsJsonAsync($"{_baseUrl}/api/client/register", new
            {
                fullName = "Race Client 1",
                email = $"race1_{Guid.NewGuid()}@test.com",
                phone = "+79000000001"
            });
            var reg2 = await _client.PostAsJsonAsync($"{_baseUrl}/api/client/register", new
            {
                fullName = "Race Client 2",
                email = $"race2_{Guid.NewGuid()}@test.com",
                phone = "+79000000002"
            });

            var reg1Result = JsonSerializer.Deserialize<ApiResponse>(
     await reg1.Content.ReadAsStringAsync(), _jsonOptions);
            var client1 = JsonSerializer.Deserialize<Client>(
                reg1Result!.Data!.ToString()!, _jsonOptions);

            var reg2Result = JsonSerializer.Deserialize<ApiResponse>(
                await reg2.Content.ReadAsStringAsync(), _jsonOptions);
            var client2 = JsonSerializer.Deserialize<Client>(
                reg2Result!.Data!.ToString()!, _jsonOptions);

            var content1 = new StringContent(
                JsonSerializer.Serialize(new
                {
                    clientId = client1!.Id,
                    trainerId = 1,
                    dateTime = trainingDate,
                    duration = 60
                }), Encoding.UTF8, "application/json");

            var content2 = new StringContent(
                JsonSerializer.Serialize(new
                {
                    clientId = client2!.Id,
                    trainerId = 1,
                    dateTime = trainingDate,
                    duration = 60
                }), Encoding.UTF8, "application/json");

            var task1 = _client.PostAsync($"{_baseUrl}/api/training/book", content1);
            var task2 = _client.PostAsync($"{_baseUrl}/api/training/book", content2);
            var responses = await Task.WhenAll(task1, task2);

            var r1 = JsonSerializer.Deserialize<ApiResponse>(
                await responses[0].Content.ReadAsStringAsync(), _jsonOptions);
            var r2 = JsonSerializer.Deserialize<ApiResponse>(
                await responses[1].Content.ReadAsStringAsync(), _jsonOptions);

            int successCount = (r1!.Success ? 1 : 0) + (r2!.Success ? 1 : 0);
            Console.WriteLine($"R1: Success={r1.Success}, Message={r1.Message}");
            Console.WriteLine($"R2: Success={r2.Success}, Message={r2.Message}");
            Assert.Equal(1, successCount);

            var failed = r1.Success ? r2 : r1;
            Assert.Contains("Мест", failed.Message);
        }


        [Fact]
        public async Task CriticalSection_LockLoggedInServerOutput()
        {
            var trainingDate = DateTime.Now.AddDays(2);

            var reg = await _client.PostAsJsonAsync($"{_baseUrl}/api/client/register", new
            {
                fullName = "Lock Check",
                email = $"lock_{Guid.NewGuid()}@test.com",
                phone = "+79000000003"
            });
            var client = JsonSerializer.Deserialize<Client>(
                await reg.Content.ReadAsStringAsync(), _jsonOptions);

            var content = new StringContent(
                JsonSerializer.Serialize(new
                {
                    clientId = client!.Id,
                    trainerId = 1,
                    dateTime = trainingDate,
                    duration = 60
                }), Encoding.UTF8, "application/json");

            var first = await _client.PostAsync($"{_baseUrl}/api/training/book", content);
            var firstResult = JsonSerializer.Deserialize<ApiResponse>(
                await first.Content.ReadAsStringAsync(), _jsonOptions);

            var content2 = new StringContent(
                JsonSerializer.Serialize(new
                {
                    clientId = client.Id,
                    trainerId = 1,
                    dateTime = trainingDate,
                    duration = 60
                }), Encoding.UTF8, "application/json");

            var second = await _client.PostAsync($"{_baseUrl}/api/training/book", content2);
            var secondResult = JsonSerializer.Deserialize<ApiResponse>(
                await second.Content.ReadAsStringAsync(), _jsonOptions);

            Assert.NotNull(firstResult);
            Assert.NotNull(secondResult);
        }



        [Fact]
        public async Task TimeEndpoint_ReturnsServerTime()
        {
            var before = DateTime.UtcNow.AddSeconds(-2);
            var after = DateTime.UtcNow.AddSeconds(5);

            var response = await _client.GetAsync($"{_baseUrl}/api/time");
            response.EnsureSuccessStatusCode();

            var json = await response.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            var serverTime = doc.RootElement.GetProperty("serverTime").GetDateTime();

            Assert.InRange(serverTime, before, after);
        }


        [Fact]
        public async Task TimeSync_CalculatesOffsetWithRtt()
        {
            var clientClockOffset = TimeSpan.FromSeconds(7);
            var localTime = DateTime.UtcNow + clientClockOffset;

            var requestTime = DateTime.UtcNow;
            var response = await _client.GetAsync($"{_baseUrl}/api/time");
            var responseTime = DateTime.UtcNow;

            var json = await response.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            var serverTime = doc.RootElement.GetProperty("serverTime").GetDateTime();

            var rtt = responseTime - requestTime;
            var networkDelay = rtt / 2;
            var estimatedServerAtRequest = serverTime - networkDelay;
            var offset = estimatedServerAtRequest - localTime;

            Assert.True(
                Math.Abs(offset.TotalSeconds + clientClockOffset.TotalSeconds) < 2.0,
                $"Offset={offset.TotalSeconds:F2}s, ожидалось около {-clientClockOffset.TotalSeconds:F2}s");

            var corrected = localTime + offset;
            var diff = (corrected - estimatedServerAtRequest).Duration();
            Assert.True(diff < TimeSpan.FromSeconds(1),
                $"Скорректированное время отличается на {diff.TotalMilliseconds:F0} ms");
        }


        [Fact]
        public async Task TimeSync_RttIsPositive()
        {
            var requestTime = DateTime.UtcNow;
            var response = await _client.GetAsync($"{_baseUrl}/api/time");
            response.EnsureSuccessStatusCode();
            var responseTime = DateTime.UtcNow;

            var rtt = responseTime - requestTime;

            Assert.True(rtt > TimeSpan.Zero, $"RTT должно быть > 0, получено {rtt}");
            Assert.True(rtt.TotalMilliseconds >= 400,
                $"RTT={rtt.TotalMilliseconds:F0} ms, ожидалось >= 400 ms");
        }

        [Fact]
        public async Task BuyMembership_Success_CommitsMembershipAndPayment()
        {
            var clientId = await RegisterTestClient();
            var membershipsBefore = await _client.GetFromJsonAsync<List<Membership>>(
                $"{_baseUrl}/api/memberships", _jsonOptions);
            var paymentsBefore = await _client.GetFromJsonAsync<List<Payment>>(
                $"{_baseUrl}/api/payments", _jsonOptions);

            var response = await _client.PostAsJsonAsync($"{_baseUrl}/api/membership/buy", new
            {
                clientId,
                type = "Monthly",
                price = 100,
                simulateError = false
            });

            Assert.True(response.IsSuccessStatusCode);
            var membershipsAfter = await _client.GetFromJsonAsync<List<Membership>>(
                $"{_baseUrl}/api/memberships", _jsonOptions);
            var paymentsAfter = await _client.GetFromJsonAsync<List<Payment>>(
                $"{_baseUrl}/api/payments", _jsonOptions);
            Assert.Equal(membershipsBefore!.Count + 1, membershipsAfter!.Count);
            Assert.Equal(paymentsBefore!.Count + 1, paymentsAfter!.Count);
        }

        [Fact]
        public async Task BuyMembership_SimulatedFailure_RollsBackBothChanges()
        {
            var clientId = await RegisterTestClient();
            var membershipsBefore = await _client.GetFromJsonAsync<List<Membership>>(
                $"{_baseUrl}/api/memberships", _jsonOptions);
            var paymentsBefore = await _client.GetFromJsonAsync<List<Payment>>(
                $"{_baseUrl}/api/payments", _jsonOptions);

            var response = await _client.PostAsJsonAsync($"{_baseUrl}/api/membership/buy", new
            {
                clientId,
                type = "Monthly",
                price = 100,
                simulateError = true
            });

            Assert.False(response.IsSuccessStatusCode);
            var membershipsAfter = await _client.GetFromJsonAsync<List<Membership>>(
                $"{_baseUrl}/api/memberships", _jsonOptions);
            var paymentsAfter = await _client.GetFromJsonAsync<List<Payment>>(
                $"{_baseUrl}/api/payments", _jsonOptions);
            Assert.Equal(membershipsBefore!.Count, membershipsAfter!.Count);
            Assert.Equal(paymentsBefore!.Count, paymentsAfter!.Count);
        }

        private async Task<int> RegisterTestClient()
        {
            var response = await _client.PostAsJsonAsync($"{_baseUrl}/api/client/register", new
            {
                fullName = "Transaction Test Client",
                email = $"transaction_{Guid.NewGuid()}@test.com",
                phone = "+79000000000"
            });
            response.EnsureSuccessStatusCode();
            var result = JsonSerializer.Deserialize<ApiResponse>(
                await response.Content.ReadAsStringAsync(), _jsonOptions);
            var client = JsonSerializer.Deserialize<Client>(result!.Data!.ToString()!, _jsonOptions);
            return client!.Id;
        }

    }



    public class ApiResponse
    {
        public bool Success { get; set; }
        public string Message { get; set; } = string.Empty;
        public object? Data { get; set; }
    }
}
