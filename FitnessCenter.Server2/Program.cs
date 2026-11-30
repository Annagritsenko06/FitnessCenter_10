
using FitnessCenter.Shared.Models;
using Npgsql;

var builder = WebApplication.CreateBuilder(args);
var connectionString = builder.Configuration.GetConnectionString("FitnessCenter")
    ?? throw new InvalidOperationException(
        "Не задана строка подключения ConnectionStrings:FitnessCenter.");
var appMode = Environment.GetEnvironmentVariable("APP_MODE") ?? "default";
var app = builder.Build();
var syncObject = new object();
var replicationState = new ReplicationState();
var consensusCluster = new ConsensusCluster();
var timeResponseDelayMs = 500;
var eventSubscribers = new System.Collections.Concurrent.ConcurrentDictionary<string, RecordingEventSubscriber>(StringComparer.Ordinal)
{
    ["Logger"] = new("Logger", TimeSpan.FromSeconds(1)),
    ["ScheduleService"] = new("ScheduleService", TimeSpan.FromSeconds(3)),
    ["NotificationService"] = new("NotificationService", TimeSpan.FromSeconds(2))
};
var brokers = new[]
{
    new EventBroker("Broker1"),
    new EventBroker("Broker2")
};
var eventTypesBySubscriber = new Dictionary<string, string[]>(StringComparer.Ordinal)
{
    ["Logger"] = FitnessEventTypes.All.ToArray(),
    ["ScheduleService"] = [FitnessEventTypes.TrainingBooked, FitnessEventTypes.TrainingCancelled],
    ["NotificationService"] = FitnessEventTypes.All.ToArray()
};
foreach (var broker in brokers)
{
    foreach (var (subscriberId, subscriber) in eventSubscribers)
    {
        broker.RegisterSubscriber(subscriber, eventTypesBySubscriber[subscriberId]);
    }
}
var eventPublisher = new EventPublisher(brokers);

app.Use(async (context, next) =>
{
    try
    {
        await next();
    }
    catch (PostgresException ex) when (
        ex.SqlState == PostgresErrorCodes.UniqueViolation ||
        ex.SqlState == PostgresErrorCodes.ForeignKeyViolation ||
        ex.SqlState == PostgresErrorCodes.CheckViolation)
    {
        Console.WriteLine($"Нарушено ограничение PostgreSQL: {ex.SqlState}");
        context.Response.StatusCode = ex.SqlState == PostgresErrorCodes.UniqueViolation
            ? StatusCodes.Status409Conflict
            : StatusCodes.Status400BadRequest;
        await context.Response.WriteAsJsonAsync(new
        {
            success = false,
            message = "Операция нарушает ограничение целостности базы данных"
        });
    }
    catch (NpgsqlException ex)
    {
        Console.WriteLine($"Ошибка PostgreSQL: {ex.Message}");
        context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        await context.Response.WriteAsJsonAsync(new
        {
            success = false,
            message = "База данных недоступна или произошла ошибка при выполнении запроса"
        });
    }
    catch (Exception ex)
    {
        Console.WriteLine($"Ошибка запроса: {ex}");
        context.Response.StatusCode = StatusCodes.Status500InternalServerError;
        await context.Response.WriteAsJsonAsync(new
        {
            success = false,
            message = "Не удалось выполнить операцию"
        });
    }
});

try
{
    await InitializeDatabase(connectionString);
}
catch (NpgsqlException ex)
{
    Console.WriteLine($"Не удалось инициализировать PostgreSQL: {ex.Message}");
    Console.WriteLine("Сервер продолжит работу; операции с данными будут недоступны до подключения БД.");
}

Console.WriteLine("      ФИТНЕС-ЦЕНТР - SERVER");
Console.WriteLine("Сервер запущен.");
Console.WriteLine($"Application mode: {appMode}");
Console.WriteLine("Доступные эндпоинты: /api/client/register, /api/training/book, /api/training/{id},");
Console.WriteLine("/api/membership/buy, /api/clients, /api/trainings, /api/trainers, /api/resource, /api/replication/*, /api/events, /api/consensus/*");

app.MapPost("/api/client/register", async (Client client) =>
{
    if (string.IsNullOrWhiteSpace(client.FullName))
    {
        return Results.BadRequest(new { success = false, message = "Имя клиента не может быть пустым" });
    }

    if (string.IsNullOrWhiteSpace(client.Email) || !client.Email.Contains('@'))
    {
        return Results.BadRequest(new { success = false, message = "Некорректный email" });
    }

    await using var connection = new NpgsqlConnection(connectionString);
    await connection.OpenAsync();
    await using var command = new NpgsqlCommand(
        "INSERT INTO clients (full_name, email, phone) VALUES (@name, @email, @phone) RETURNING id",
        connection);
    command.Parameters.AddWithValue("name", client.FullName);
    command.Parameters.AddWithValue("email", client.Email);
    command.Parameters.AddWithValue("phone", client.Phone ?? string.Empty);
    client.Id = (int)(await command.ExecuteScalarAsync() ?? 0);

    Console.WriteLine($"[EVENT] ClientRegistered: {client.FullName} (ID: {client.Id})");
    return Results.Ok(new { success = true, message = "Клиент успешно зарегистрирован", data = client });
});

app.MapPost("/api/training/book", async (BookTrainingRequest request) =>
{
    Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] Client {request.ClientId} → START BOOKING");

    if (request.Duration is not (30 or 60))
    {
        return Results.BadRequest(new { success = false, message = "Длительность должна быть 30 или 60 минут" });
    }

    var trainingDate = DateTime.SpecifyKind(request.DateTime, DateTimeKind.Utc);
    if (trainingDate < DateTime.UtcNow)
    {
        return Results.BadRequest(new { success = false, message = "Дата тренировки не может быть в прошлом" });
    }

    await using (var validationConnection = new NpgsqlConnection(connectionString))
    {
        await validationConnection.OpenAsync();
        await using var validationCommand = new NpgsqlCommand(
            "SELECT EXISTS (SELECT 1 FROM clients WHERE id = @clientId), " +
            "EXISTS (SELECT 1 FROM trainers WHERE id = @trainerId)",
            validationConnection);
        validationCommand.Parameters.AddWithValue("clientId", request.ClientId);
        validationCommand.Parameters.AddWithValue("trainerId", request.TrainerId);
        await using var reader = await validationCommand.ExecuteReaderAsync();
        await reader.ReadAsync();
        if (!reader.GetBoolean(0))
        {
            return Results.NotFound(new { success = false, message = "Клиент не найден" });
        }
        if (!reader.GetBoolean(1))
        {
            return Results.NotFound(new { success = false, message = "Тренер не найден" });
        }
    }

    await Task.Delay(10000);

    lock (syncObject)
    {
        Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] Client {request.ClientId} → LOCK");
        if (!replicationState.TryGetActiveInstance(out var activeInstance))
        {
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] Primary → UNAVAILABLE; Replica → UNAVAILABLE");
            return Results.Problem(
                "Primary и Replica недоступны. Запись на тренировку невозможна.",
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }
        if (activeInstance == StorageInstance.Primary && !replicationState.ReplicaAvailable)
        {
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] Replication → FAIL; Replica → UNAVAILABLE");
            return Results.Problem(
                "Replica недоступна. Изменение отменено, чтобы не нарушить согласованность данных.",
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        var trainingTable = activeInstance == StorageInstance.Primary ? "trainings" : "replica_trainings";
        Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] {activeInstance} → CHECK");
        using var connection = new NpgsqlConnection(connectionString);
        connection.Open();
        using var transaction = connection.BeginTransaction();
        using (var lockCommand = new NpgsqlCommand(
            $"LOCK TABLE {trainingTable} IN EXCLUSIVE MODE",
            connection,
            transaction))
        {
            lockCommand.ExecuteNonQuery();
        }
        using var resourceCommand = new NpgsqlCommand(
            $"SELECT COALESCE(MAX(available_places), 1) FROM {trainingTable}",
            connection,
            transaction);
        var availablePlaces = Convert.ToInt32(resourceCommand.ExecuteScalar());

        Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] {activeInstance} → AVAILABLE; AvailablePlaces = {availablePlaces}");
        if (availablePlaces <= 0)
        {
            transaction.Rollback();
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] Client {request.ClientId} → FAIL; UNLOCK");
            return Results.BadRequest(new { success = false, message = "Мест на тренировку больше нет" });
        }

        using var insertCommand = new NpgsqlCommand(
            $"INSERT INTO {trainingTable} " +
            "(client_id, trainer_id, training_date, duration_minutes, status, available_places) " +
            "VALUES (@clientId, @trainerId, @date, @duration, 'Scheduled', @availablePlaces) RETURNING id",
            connection,
            transaction);
        insertCommand.Parameters.AddWithValue("clientId", request.ClientId);
        insertCommand.Parameters.AddWithValue("trainerId", request.TrainerId);
        insertCommand.Parameters.AddWithValue("date", trainingDate);
        insertCommand.Parameters.AddWithValue("duration", request.Duration);
        insertCommand.Parameters.AddWithValue("availablePlaces", availablePlaces - 1);
        var id = (int)(insertCommand.ExecuteScalar() ?? 0);

        using var updateCommand = new NpgsqlCommand(
            $"UPDATE {trainingTable} SET available_places = @availablePlaces",
            connection,
            transaction);
        updateCommand.Parameters.AddWithValue("availablePlaces", availablePlaces - 1);
        updateCommand.ExecuteNonQuery();
        if (activeInstance == StorageInstance.Primary)
        {
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] Replication → START");
            CopyTrainingsTable(connection, transaction, StorageInstance.Primary);
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] Replication → SUCCESS");
        }
        else
        {
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] Request redirected to Replica");
        }
        transaction.Commit();

        var training = new Training
        {
            Id = id,
            ClientId = request.ClientId,
            TrainerId = request.TrainerId,
            DateTime = trainingDate,
            DurationMinutes = request.Duration,
            AvailablePlaces = availablePlaces - 1,
            Status = "Scheduled"
        };
        Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] Client {request.ClientId} → SUCCESS via {activeInstance}; UNLOCK");
        Console.WriteLine($"[EVENT] TrainingBooked: Client {request.ClientId} → Trainer {request.TrainerId} at {trainingDate:O}");
        var publication = eventPublisher.Publish(PubSubEvent.Create(
            FitnessEventTypes.TrainingBooked,
            training.Id,
            training.ClientId,
            new Dictionary<string, string>
            {
                ["trainerId"] = training.TrainerId.ToString(),
                ["trainingDate"] = training.DateTime.ToString("O"),
                ["durationMinutes"] = training.DurationMinutes.ToString()
            }));
        return Results.Ok(new
        {
            success = true,
            message = publication.Success
                ? "Тренировка успешно забронирована"
                : $"Тренировка забронирована, но событие не опубликовано: {publication.Message}",
            data = training,
            eventPublication = publication
        });
    }
});

app.MapDelete("/api/training/{id:int}", (int id) =>
{
    lock (syncObject)
    {
        if (!replicationState.TryGetActiveInstance(out var activeInstance))
        {
            return Results.Problem(
                "Primary и Replica недоступны. Отмена тренировки невозможна.",
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }
        if (activeInstance == StorageInstance.Primary && !replicationState.ReplicaAvailable)
        {
            return Results.Problem(
                "Replica недоступна. Изменение отменено, чтобы не нарушить согласованность данных.",
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        var trainingTable = activeInstance == StorageInstance.Primary ? "trainings" : "replica_trainings";
        using var connection = new NpgsqlConnection(connectionString);
        connection.Open();
        using var transaction = connection.BeginTransaction();
        using (var lockCommand = new NpgsqlCommand(
            $"LOCK TABLE {trainingTable} IN EXCLUSIVE MODE",
            connection,
            transaction))
        {
            lockCommand.ExecuteNonQuery();
        }
        using var findCommand = new NpgsqlCommand(
            $"SELECT client_id, trainer_id, training_date, duration_minutes, status, available_places " +
            $"FROM {trainingTable} WHERE id = @id",
            connection,
            transaction);
        findCommand.Parameters.AddWithValue("id", id);
        using var reader = findCommand.ExecuteReader();
        if (!reader.Read())
        {
            reader.Close();
            transaction.Rollback();
            return Results.NotFound(new { success = false, message = "Тренировка не найдена" });
        }

        var training = new Training
        {
            Id = id,
            ClientId = reader.GetInt32(0),
            TrainerId = reader.GetInt32(1),
            DateTime = reader.GetDateTime(2),
            DurationMinutes = reader.GetInt32(3),
            Status = reader.GetString(4),
            AvailablePlaces = reader.GetInt32(5)
        };
        reader.Close();

        if (training.Status == "Cancelled")
        {
            transaction.Rollback();
            return Results.BadRequest(new { success = false, message = "Тренировка уже отменена" });
        }

        using var cancelCommand = new NpgsqlCommand(
            $"UPDATE {trainingTable} SET status = 'Cancelled' WHERE id = @id",
            connection,
            transaction);
        cancelCommand.Parameters.AddWithValue("id", id);
        cancelCommand.ExecuteNonQuery();
        using var resourceCommand = new NpgsqlCommand(
            $"UPDATE {trainingTable} SET available_places = @availablePlaces",
            connection,
            transaction);
        resourceCommand.Parameters.AddWithValue("availablePlaces", training.AvailablePlaces + 1);
        resourceCommand.ExecuteNonQuery();
        if (activeInstance == StorageInstance.Primary)
        {
            CopyTrainingsTable(connection, transaction, StorageInstance.Primary);
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] Replication → SUCCESS");
        }
        else
        {
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] Request redirected to Replica");
        }
        transaction.Commit();

        training.Status = "Cancelled";
        training.AvailablePlaces++;
        Console.WriteLine($"[EVENT] TrainingCancelled: {id}; resource place returned");
        var publication = eventPublisher.Publish(PubSubEvent.Create(
            FitnessEventTypes.TrainingCancelled,
            training.Id,
            training.ClientId,
            new Dictionary<string, string>
            {
                ["trainerId"] = training.TrainerId.ToString(),
                ["trainingDate"] = training.DateTime.ToString("O")
            }));
        return Results.Ok(new
        {
            success = true,
            message = publication.Success
                ? "Тренировка успешно отменена"
                : $"Тренировка отменена, но событие не опубликовано: {publication.Message}",
            data = training,
            eventPublication = publication
        });
    }
});

app.MapPost("/api/membership/buy", async (BuyMembershipRequest request) =>
{
    if (request.Type is not ("Monthly" or "Yearly"))
    {
        return Results.BadRequest(new { success = false, message = "Тип абонемента должен быть Monthly или Yearly" });
    }

    var expectedPrice = request.Type == "Monthly" ? 100m : 300m;
    if (request.Price != expectedPrice)
    {
        return Results.BadRequest(new { success = false, message = "Неверная цена" });
    }

    await using var connection = new NpgsqlConnection(connectionString);
    await connection.OpenAsync();
    await using (var clientCheck = new NpgsqlCommand(
        "SELECT EXISTS (SELECT 1 FROM clients WHERE id = @clientId)", connection))
    {
        clientCheck.Parameters.AddWithValue("clientId", request.ClientId);
        if (!(bool)(await clientCheck.ExecuteScalarAsync() ?? false))
        {
            return Results.NotFound(new { success = false, message = "Клиент не найден" });
        }
    }
    await using var transaction = await connection.BeginTransactionAsync();
    try
    {
        var now = DateTime.UtcNow;
        var endDate = request.Type == "Yearly" ? now.AddYears(1) : now.AddMonths(1);
        await using var membershipCommand = new NpgsqlCommand(
            "INSERT INTO memberships (client_id, type, start_date, end_date, price) " +
            "VALUES (@clientId, @type, @startDate, @endDate, @price) RETURNING id",
            connection,
            transaction);
        membershipCommand.Parameters.AddWithValue("clientId", request.ClientId);
        membershipCommand.Parameters.AddWithValue("type", request.Type);
        membershipCommand.Parameters.AddWithValue("startDate", now);
        membershipCommand.Parameters.AddWithValue("endDate", endDate);
        membershipCommand.Parameters.AddWithValue("price", request.Price);
        var membershipId = (int)(await membershipCommand.ExecuteScalarAsync() ?? 0);
        Console.WriteLine($"[TRANSACTION] Membership insert SUCCESS: {membershipId}");

        if (request.SimulateError)
        {
            await transaction.RollbackAsync();
            Console.WriteLine("[TRANSACTION] Simulated error → ROLLBACK; membership and payment were not saved");
            return Results.BadRequest(new
            {
                success = false,
                message = "Ошибка после создания абонемента; выполнен ROLLBACK"
            });
        }

        await using var paymentCommand = new NpgsqlCommand(
            "INSERT INTO payments (client_id, membership_id, amount, payment_date, purpose) " +
            "VALUES (@clientId, @membershipId, @amount, @date, @purpose) RETURNING id",
            connection,
            transaction);
        paymentCommand.Parameters.AddWithValue("clientId", request.ClientId);
        paymentCommand.Parameters.AddWithValue("membershipId", membershipId);
        paymentCommand.Parameters.AddWithValue("amount", request.Price);
        paymentCommand.Parameters.AddWithValue("date", now);
        paymentCommand.Parameters.AddWithValue("purpose", $"Membership {request.Type}");
        var paymentId = (int)(await paymentCommand.ExecuteScalarAsync() ?? 0);
        await transaction.CommitAsync();

        Console.WriteLine($"[TRANSACTION] Payment insert SUCCESS: {paymentId}; COMMIT");
        var publication = eventPublisher.Publish(PubSubEvent.Create(
            FitnessEventTypes.MembershipPurchased,
            membershipId,
            request.ClientId,
            new Dictionary<string, string>
            {
                ["type"] = request.Type,
                ["price"] = request.Price.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["paymentId"] = paymentId.ToString()
            }));
        return Results.Ok(new
        {
            success = true,
            message = publication.Success
                ? "Абонемент успешно приобретен, платеж сохранен (COMMIT)"
                : $"Абонемент приобретен, но событие не опубликовано: {publication.Message}",
            eventPublication = publication,
            data = new Membership
            {
                Id = membershipId,
                ClientId = request.ClientId,
                Type = request.Type,
                StartDate = now,
                EndDate = endDate,
                Price = request.Price
            }
        });
    }
    catch
    {
        await transaction.RollbackAsync();
        throw;
    }
});

app.MapGet("/api/time", async () =>
{
    var serverTime = DateTime.UtcNow;
    await Task.Delay(timeResponseDelayMs);
    return Results.Ok(new { serverTime });
});

app.MapGet("/api/clients", async () =>
{
    await using var connection = new NpgsqlConnection(connectionString);
    await connection.OpenAsync();
    await using var command = new NpgsqlCommand(
        "SELECT id, full_name, email, phone FROM clients ORDER BY id", connection);
    await using var reader = await command.ExecuteReaderAsync();
    var clients = new List<Client>();
    while (await reader.ReadAsync())
    {
        clients.Add(new Client
        {
            Id = reader.GetInt32(0),
            FullName = reader.GetString(1),
            Email = reader.GetString(2),
            Phone = reader.GetString(3)
        });
    }
    return Results.Ok(clients);
});

app.MapGet("/api/trainings", async () =>
{
    if (!replicationState.TryGetActiveInstance(out var activeInstance))
    {
        return Results.Problem(
            "Primary и Replica недоступны. Список тренировок получить невозможно.",
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    var trainingTable = activeInstance == StorageInstance.Primary ? "trainings" : "replica_trainings";
    await using var connection = new NpgsqlConnection(connectionString);
    await connection.OpenAsync();
    await using var command = new NpgsqlCommand(
        $"SELECT id, client_id, trainer_id, training_date, duration_minutes, status, available_places " +
        $"FROM {trainingTable} ORDER BY id",
        connection);
    await using var reader = await command.ExecuteReaderAsync();
    var trainings = new List<Training>();
    while (await reader.ReadAsync())
    {
        trainings.Add(new Training
        {
            Id = reader.GetInt32(0),
            ClientId = reader.GetInt32(1),
            TrainerId = reader.GetInt32(2),
            DateTime = reader.GetDateTime(3),
            DurationMinutes = reader.GetInt32(4),
            Status = reader.GetString(5),
            AvailablePlaces = reader.GetInt32(6)
        });
    }
    return Results.Ok(trainings);
});

app.MapGet("/api/trainers", async () =>
{
    await using var connection = new NpgsqlConnection(connectionString);
    await connection.OpenAsync();
    await using var command = new NpgsqlCommand(
        "SELECT id, full_name, specialization FROM trainers ORDER BY id", connection);
    await using var reader = await command.ExecuteReaderAsync();
    var trainers = new List<Trainer>();
    while (await reader.ReadAsync())
    {
        trainers.Add(new Trainer
        {
            Id = reader.GetInt32(0),
            FullName = reader.GetString(1),
            Specialization = reader.GetString(2)
        });
    }
    return Results.Ok(trainers);
});

app.MapGet("/api/memberships", async () =>
{
    await using var connection = new NpgsqlConnection(connectionString);
    await connection.OpenAsync();
    await using var command = new NpgsqlCommand(
        "SELECT id, client_id, type, start_date, end_date, price FROM memberships ORDER BY id", connection);
    await using var reader = await command.ExecuteReaderAsync();
    var memberships = new List<Membership>();
    while (await reader.ReadAsync())
    {
        memberships.Add(new Membership
        {
            Id = reader.GetInt32(0),
            ClientId = reader.GetInt32(1),
            Type = reader.GetString(2),
            StartDate = reader.GetDateTime(3),
            EndDate = reader.GetDateTime(4),
            Price = reader.GetDecimal(5)
        });
    }
    return Results.Ok(memberships);
});

app.MapGet("/api/payments", async () =>
{
    await using var connection = new NpgsqlConnection(connectionString);
    await connection.OpenAsync();
    await using var command = new NpgsqlCommand(
        "SELECT id, client_id, amount, payment_date, purpose FROM payments ORDER BY id", connection);
    await using var reader = await command.ExecuteReaderAsync();
    var payments = new List<Payment>();
    while (await reader.ReadAsync())
    {
        payments.Add(new Payment
        {
            Id = reader.GetInt32(0),
            ClientId = reader.GetInt32(1),
            Amount = reader.GetDecimal(2),
            Date = reader.GetDateTime(3),
            Purpose = reader.GetString(4)
        });
    }
    return Results.Ok(payments);
});

app.MapGet("/api/resource", () =>
{
    lock (syncObject)
    {
        if (!replicationState.TryGetActiveInstance(out var activeInstance))
        {
            return Results.Problem(
                "Primary и Replica недоступны. Состояние свободных мест получить невозможно.",
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        using var connection = new NpgsqlConnection(connectionString);
        connection.Open();
        using var command = new NpgsqlCommand(
            "SELECT COALESCE((SELECT MAX(available_places) FROM trainings), 1), " +
            "COALESCE((SELECT MAX(available_places) FROM replica_trainings), 1), " +
            "EXISTS (SELECT * FROM trainings EXCEPT SELECT * FROM replica_trainings) OR " +
            "EXISTS (SELECT * FROM replica_trainings EXCEPT SELECT * FROM trainings)",
            connection);
        using var reader = command.ExecuteReader();
        if (!reader.Read() || reader.IsDBNull(0) || reader.IsDBNull(1))
        {
            return Results.Problem("Не удалось прочитать состояние Primary и Replica.", statusCode: 503);
        }

        var primaryPlaces = reader.GetInt32(0);
        var replicaPlaces = reader.GetInt32(1);
        var trainingsDiffer = reader.GetBoolean(2);
        reader.Close();
        var copiesCanBeDisplayed = !trainingsDiffer &&
            replicationState.PrimaryAvailable &&
            replicationState.ReplicaAvailable;
        return Results.Ok(new
        {
            availablePlaces = activeInstance == StorageInstance.Primary ? primaryPlaces : replicaPlaces,
            activeInstance = activeInstance.ToString(),
            primaryStatus = replicationState.PrimaryAvailable ? "AVAILABLE" : "UNAVAILABLE",
            replicaStatus = replicationState.ReplicaAvailable ? "AVAILABLE" : "UNAVAILABLE",
            primaryPlaces,
            replicaPlaces,
            primaryTrainings = copiesCanBeDisplayed ? ReadTrainingTable(connection, "trainings") : null,
            replicaTrainings = copiesCanBeDisplayed ? ReadTrainingTable(connection, "replica_trainings") : null,
            synchronized = !trainingsDiffer
        });
    }
});

app.MapPost("/api/replication/primary/fail", () =>
{
    lock (syncObject)
    {
        replicationState.SetPrimaryAvailable(false);
        Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] Primary → UNAVAILABLE; Failover → START");
        return Results.Ok(new
        {
            success = true,
            message = replicationState.ReplicaAvailable
                ? "Primary отключен. Запросы будут выполняться через Replica."
                : "Primary отключен; Replica также недоступна.",
            primaryStatus = "UNAVAILABLE",
            replicaStatus = replicationState.ReplicaAvailable ? "AVAILABLE" : "UNAVAILABLE"
        });
    }
});

app.MapPost("/api/replication/primary/recover", () =>
{
    lock (syncObject)
    {
        if (replicationState.PrimaryAvailable)
        {
            return Results.Ok(new
            {
                success = true,
                message = "Primary уже доступен.",
                primaryStatus = "AVAILABLE",
                replicaStatus = replicationState.ReplicaAvailable ? "AVAILABLE" : "UNAVAILABLE"
            });
        }

        if (!replicationState.TryGetRecoverySource(StorageInstance.Primary, out var source))
        {
            return Results.Problem(
                "Primary не восстановлен: для синхронизации необходима доступная Replica.",
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        using (var connection = new NpgsqlConnection(connectionString))
        {
            connection.Open();
            SynchronizeTrainingsTable(connection, source);
        }

        replicationState.SetPrimaryAvailable(true);
        Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] Primary → AVAILABLE; synchronization verified");
        return Results.Ok(new
        {
            success = true,
            message = "Primary восстановлен и синхронизирован с Replica.",
            primaryStatus = "AVAILABLE",
            replicaStatus = replicationState.ReplicaAvailable ? "AVAILABLE" : "UNAVAILABLE"
        });
    }
});

app.MapPost("/api/replication/synchronize", () =>
{
    lock (syncObject)
    {
        if (!replicationState.PrimaryAvailable || !replicationState.ReplicaAvailable)
        {
            return Results.Problem(
                "Для синхронизации Primary и Replica должны быть доступны.",
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        using var connection = new NpgsqlConnection(connectionString);
        connection.Open();
        SynchronizeTrainingsTable(connection, StorageInstance.Replica);
        Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] Recovery synchronization → SUCCESS; trainings are synchronized");
        return Results.Ok(new { success = true, message = "Синхронизирована таблица тренировок." });
    }
});

app.MapPost("/api/replication/replica/fail", () =>
{
    lock (syncObject)
    {
        replicationState.SetReplicaAvailable(false);
        Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] Replica → UNAVAILABLE");
        return Results.Ok(new { success = true, message = "Replica отключена." });
    }
});

app.MapPost("/api/replication/replica/recover", () =>
{
    lock (syncObject)
    {
        if (replicationState.ReplicaAvailable)
        {
            return Results.Ok(new
            {
                success = true,
                message = "Replica уже доступна.",
                primaryStatus = replicationState.PrimaryAvailable ? "AVAILABLE" : "UNAVAILABLE",
                replicaStatus = "AVAILABLE"
            });
        }

        if (!replicationState.TryGetRecoverySource(StorageInstance.Replica, out var source))
        {
            return Results.Problem(
                "Replica не восстановлена: для синхронизации необходим доступный Primary.",
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        using (var connection = new NpgsqlConnection(connectionString))
        {
            connection.Open();
            SynchronizeTrainingsTable(connection, source);
        }

        replicationState.SetReplicaAvailable(true);
        Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] Replica → AVAILABLE; synchronization verified");
        return Results.Ok(new
        {
            success = true,
            message = "Replica восстановлена и синхронизирована с Primary.",
            primaryStatus = replicationState.PrimaryAvailable ? "AVAILABLE" : "UNAVAILABLE",
            replicaStatus = "AVAILABLE"
        });
    }
});

app.MapGet("/api/events", () =>
{
    var analyticsRegistered = eventSubscribers.TryGetValue("AnalyticsService", out var analyticsSubscriber);
    var eventCounts = analyticsRegistered
        ? analyticsSubscriber!.ReceivedEvents
            .GroupBy(message => message.EventType)
            .ToDictionary(group => group.Key, group => group.Count())
        : new Dictionary<string, int>();

    return Results.Ok(new
    {
        brokers = brokers.Select(broker => new
        {
            broker.Id,
            status = broker.IsAvailable ? "AVAILABLE" : "UNAVAILABLE",
            pendingCount = broker.PendingCount,
            subscriptions = broker.Subscriptions,
            publishedEvents = broker.PublishedEvents,
            deliveries = broker.Deliveries
        }),
        subscribers = eventSubscribers.Values.Select(subscriber => new
        {
            subscriber.Id,
            status = subscriber.IsAvailable ? "AVAILABLE" : "UNAVAILABLE",
            receivedEvents = subscriber.ReceivedEvents
        }),
        analytics = new
        {
            registered = analyticsRegistered,
            receivedEvents = eventCounts.Values.Sum(),
            eventsByType = eventCounts
        }
    });
});

app.MapPost("/api/events/subscribers/analytics/register", () =>
{
    const string analyticsId = "AnalyticsService";
    var analytics = new RecordingEventSubscriber(analyticsId, TimeSpan.Zero);
    var added = eventSubscribers.TryAdd(analyticsId, analytics);
    if (!added)
    {
        analytics = eventSubscribers[analyticsId];
    }

    foreach (var broker in brokers)
    {
        broker.RegisterSubscriber(analytics, FitnessEventTypes.All);
    }

    if (added)
    {
        Console.WriteLine($"[{DateTime.UtcNow:HH:mm:ss.fff}] Subscriber registered: {analyticsId}");
    }

    return Results.Ok(new
    {
        success = true,
        message = added
            ? "AnalyticsService зарегистрирован и подписан на все события."
            : "AnalyticsService уже зарегистрирован."
    });
});

app.MapPost("/api/events/subscribers/{subscriberId}/fail", (string subscriberId) =>
{
    if (!eventSubscribers.TryGetValue(subscriberId, out var subscriber))
    {
        return Results.NotFound(new { success = false, message = "Subscriber не зарегистрирован." });
    }

    subscriber.SetAvailability(false);
    Console.WriteLine($"[{DateTime.UtcNow:HH:mm:ss.fff}] Subscriber {subscriberId} → UNAVAILABLE");
    return Results.Ok(new { success = true, message = $"Subscriber {subscriberId} отключен." });
});

app.MapPost("/api/events/subscribers/{subscriberId}/subscriptions/{eventType}", (string subscriberId, string eventType) =>
{
    if (!eventSubscribers.ContainsKey(subscriberId))
    {
        return Results.NotFound(new { success = false, message = "Subscriber не зарегистрирован." });
    }

    if (!FitnessEventTypes.All.Contains(eventType))
    {
        return Results.BadRequest(new { success = false, message = "Неизвестный тип события." });
    }

    foreach (var broker in brokers)
    {
        broker.Subscribe(subscriberId, eventType);
    }

    return Results.Ok(new
    {
        success = true,
        message = $"{subscriberId} подписан на {eventType}."
    });
});

app.MapPost("/api/events/subscribers/{subscriberId}/recover", (string subscriberId) =>
{
    if (!eventSubscribers.TryGetValue(subscriberId, out var subscriber))
    {
        return Results.NotFound(new { success = false, message = "Subscriber не зарегистрирован." });
    }

    subscriber.SetAvailability(true);
    return Results.Ok(new
    {
        success = true,
        message = $"Subscriber {subscriberId} восстановлен; Broker проверит очередь в течение 10 секунд."
    });
});

app.MapPost("/api/events/brokers/{brokerId}/fail", (string brokerId) =>
{
    var broker = brokers.FirstOrDefault(candidate => candidate.Id == brokerId);
    if (broker is null)
    {
        return Results.NotFound(new { success = false, message = "Broker не зарегистрирован." });
    }

    broker.SetAvailability(false);
    Console.WriteLine($"[{DateTime.UtcNow:HH:mm:ss.fff}] Broker {brokerId} → UNAVAILABLE");
    return Results.Ok(new { success = true, message = $"Broker {brokerId} отключен." });
});

app.MapPost("/api/events/brokers/{brokerId}/recover", async (string brokerId) =>
{
    var broker = brokers.FirstOrDefault(candidate => candidate.Id == brokerId);
    if (broker is null)
    {
        return Results.NotFound(new { success = false, message = "Broker не зарегистрирован." });
    }

    broker.SetAvailability(true);
    await broker.RetryPendingAsync();
    return Results.Ok(new { success = true, message = $"Broker {brokerId} восстановлен; очередь обработана повторно." });
});

app.MapPost("/api/events/retry", async () =>
{
    foreach (var broker in brokers.Where(candidate => candidate.IsAvailable))
    {
        await broker.RetryPendingAsync();
    }

    return Results.Ok(new { success = true, message = "Выполнена повторная доставка ожидающих событий." });
});

app.MapGet("/api/consensus/nodes", () =>
{
    var nodes = consensusCluster.GetNodes();
    return Results.Ok(new
    {
        nodes,
        leaderId = nodes.SingleOrDefault(node => node.Role == "LEADER")?.Id,
        availableNodes = nodes.Count(node => node.Status == "AVAILABLE"),
        totalNodes = consensusCluster.NodeCount,
        majority = consensusCluster.Majority
    });
});

app.MapGet("/api/consensus/journal", () => Results.Ok(consensusCluster.GetJournal()));

app.MapPost("/api/consensus/election", () =>
{
    var leader = consensusCluster.ElectLeader();
    return Results.Ok(new
    {
        success = leader is not null,
        message = leader is null ? "Выбрать лидера не удалось: нет доступных узлов." : $"Node {leader.Id} elected as LEADER.",
        leaderId = leader?.Id,
        nodes = consensusCluster.GetNodes()
    });
});

app.MapPost("/api/consensus/nodes/{nodeId:int}/fail", (int nodeId) =>
{
    if (!consensusCluster.SetNodeAvailability(nodeId, available: false))
    {
        return Results.NotFound(new { success = false, message = $"Узел {nodeId} не найден." });
    }

    return Results.Ok(new
    {
        success = true,
        message = $"Node {nodeId} отказал. Если это был лидер, выполнен повторный выбор.",
        leaderId = consensusCluster.LeaderId,
        nodes = consensusCluster.GetNodes()
    });
});

app.MapPost("/api/consensus/nodes/{nodeId:int}/recover", (int nodeId) =>
{
    if (!consensusCluster.SetNodeAvailability(nodeId, available: true))
    {
        return Results.NotFound(new { success = false, message = $"Узел {nodeId} не найден." });
    }

    return Results.Ok(new
    {
        success = true,
        message = $"Node {nodeId} восстановлен; лидер выбран повторно.",
        leaderId = consensusCluster.LeaderId,
        nodes = consensusCluster.GetNodes()
    });
});

app.MapPost("/api/consensus/nodes/{nodeId:int}/vote", (int nodeId, ConsensusVoteRequest request) =>
{
    var node = consensusCluster.GetNode(nodeId);
    if (node is null)
    {
        return Results.NotFound(new { success = false, message = $"Узел {nodeId} не найден." });
    }
    if (node.Status != "AVAILABLE")
    {
        return Results.Conflict(new { success = false, message = $"Недоступный узел {nodeId} не может голосовать." });
    }
    if (!consensusCluster.SetVote(nodeId, request.Yes))
    {
        return Results.Conflict(new { success = false, message = $"Не удалось задать голос узла {nodeId}." });
    }

    return Results.Ok(new
    {
        success = true,
        message = $"Node {nodeId} будет голосовать {(request.Yes ? "YES" : "NO")}.",
        node = consensusCluster.GetNode(nodeId)
    });
});

app.MapPost("/api/consensus/proposals", (ConsensusProposalRequest request) =>
{
    if (string.IsNullOrWhiteSpace(request.Value))
    {
        return Results.BadRequest(new { success = false, message = "Предложение не может быть пустым." });
    }

    return Results.Ok(consensusCluster.Propose(request.Value));
});

app.Run();

static async Task InitializeDatabase(string connectionString)
{
    await using var connection = new NpgsqlConnection(connectionString);
    await connection.OpenAsync();
    var primaryHasAvailablePlaces = await HasColumn(connection, "trainings", "available_places");
    var replicaHasAvailablePlaces = await HasColumn(connection, "replica_trainings", "available_places");
    var legacyPrimaryPlaces = primaryHasAvailablePlaces
        ? null
        : await ReadLegacyPlaces(connection, "resources");
    var legacyReplicaPlaces = replicaHasAvailablePlaces
        ? null
        : await ReadLegacyPlaces(connection, "replica_resources");

    const string schema = """
        CREATE TABLE IF NOT EXISTS clients (
            id integer GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
            full_name text NOT NULL CHECK (length(trim(full_name)) > 0),
            email text NOT NULL UNIQUE,
            phone text NOT NULL DEFAULT ''
        );
        CREATE TABLE IF NOT EXISTS trainers (
            id integer GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
            full_name text NOT NULL UNIQUE,
            specialization text NOT NULL
        );
        CREATE TABLE IF NOT EXISTS trainings (
            id integer GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
            client_id integer NOT NULL REFERENCES clients(id),
            trainer_id integer NOT NULL REFERENCES trainers(id),
            training_date timestamp with time zone NOT NULL,
            duration_minutes integer NOT NULL CHECK (duration_minutes IN (30, 60)),
            status text NOT NULL CHECK (status IN ('Scheduled', 'Completed', 'Cancelled')),
            available_places integer NOT NULL DEFAULT 1 CHECK (available_places >= 0)
        );
        CREATE TABLE IF NOT EXISTS replica_trainings (
            id integer GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
            client_id integer NOT NULL REFERENCES clients(id),
            trainer_id integer NOT NULL REFERENCES trainers(id),
            training_date timestamp with time zone NOT NULL,
            duration_minutes integer NOT NULL CHECK (duration_minutes IN (30, 60)),
            status text NOT NULL CHECK (status IN ('Scheduled', 'Completed', 'Cancelled')),
            available_places integer NOT NULL DEFAULT 1 CHECK (available_places >= 0)
        );
        ALTER TABLE trainings ADD COLUMN IF NOT EXISTS
            available_places integer NOT NULL DEFAULT 1 CHECK (available_places >= 0);
        ALTER TABLE replica_trainings ADD COLUMN IF NOT EXISTS
            available_places integer NOT NULL DEFAULT 1 CHECK (available_places >= 0);
        CREATE TABLE IF NOT EXISTS memberships (
            id integer GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
            client_id integer NOT NULL REFERENCES clients(id),
            type text NOT NULL CHECK (type IN ('Monthly', 'Yearly')),
            start_date timestamp with time zone NOT NULL,
            end_date timestamp with time zone NOT NULL,
            price numeric(10, 2) NOT NULL CHECK (price > 0)
        );
        CREATE TABLE IF NOT EXISTS payments (
            id integer GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
            client_id integer NOT NULL REFERENCES clients(id),
            membership_id integer NOT NULL UNIQUE REFERENCES memberships(id),
            amount numeric(10, 2) NOT NULL CHECK (amount > 0),
            payment_date timestamp with time zone NOT NULL,
            purpose text NOT NULL
        );
        INSERT INTO trainers (full_name, specialization)
        VALUES ('Анна Иванова', 'Йога'), ('Петр Сидоров', 'Силовой тренинг')
        ON CONFLICT (full_name) DO NOTHING;
        INSERT INTO replica_trainings
            (id, client_id, trainer_id, training_date, duration_minutes, status, available_places)
        SELECT id, client_id, trainer_id, training_date, duration_minutes, status, available_places
        FROM trainings
        WHERE NOT EXISTS (SELECT 1 FROM replica_trainings);
        SELECT setval(
            pg_get_serial_sequence('replica_trainings', 'id'),
            COALESCE((SELECT MAX(id) FROM replica_trainings), 1),
            EXISTS (SELECT 1 FROM replica_trainings));
        DROP TABLE IF EXISTS replica_resources;
        DROP TABLE IF EXISTS resources;
        """;
    await using var command = new NpgsqlCommand(schema, connection);
    await command.ExecuteNonQueryAsync();

    if (legacyPrimaryPlaces is int primaryPlaces)
    {
        await SetAvailablePlaces(connection, "trainings", primaryPlaces);
    }
    if (legacyReplicaPlaces is int replicaPlaces)
    {
        await SetAvailablePlaces(connection, "replica_trainings", replicaPlaces);
    }
}

static async Task<bool> HasColumn(NpgsqlConnection connection, string table, string column)
{
    using var command = new NpgsqlCommand(
        "SELECT EXISTS (" +
        "SELECT 1 FROM information_schema.columns " +
        "WHERE table_schema = current_schema() AND table_name = @table AND column_name = @column)",
        connection);
    command.Parameters.AddWithValue("table", table);
    command.Parameters.AddWithValue("column", column);
    return (bool)(await command.ExecuteScalarAsync() ?? false);
}

static async Task<int?> ReadLegacyPlaces(NpgsqlConnection connection, string table)
{
    using var existsCommand = new NpgsqlCommand("SELECT to_regclass(@table)::text", connection);
    existsCommand.Parameters.AddWithValue("table", table);
    if (await existsCommand.ExecuteScalarAsync() is not string)
    {
        return null;
    }

    using var command = new NpgsqlCommand(
        $"SELECT available_places FROM {table} WHERE id = 1",
        connection);
    var value = await command.ExecuteScalarAsync();
    return value is null or DBNull ? null : Convert.ToInt32(value);
}

static async Task SetAvailablePlaces(NpgsqlConnection connection, string table, int availablePlaces)
{
    await using var command = new NpgsqlCommand(
        $"UPDATE {table} SET available_places = @availablePlaces",
        connection);
    command.Parameters.AddWithValue("availablePlaces", availablePlaces);
    await command.ExecuteNonQueryAsync();
}

static void CopyTrainingsTable(
    NpgsqlConnection connection,
    NpgsqlTransaction transaction,
    StorageInstance source)
{
    var (sourceTable, destinationTable) = source == StorageInstance.Primary
        ? ("trainings", "replica_trainings")
        : ("replica_trainings", "trainings");

    using var deleteCommand = new NpgsqlCommand(
        $"DELETE FROM {destinationTable}",
        connection,
        transaction);
    deleteCommand.ExecuteNonQuery();

    using var copyCommand = new NpgsqlCommand(
        $"INSERT INTO {destinationTable} " +
        "(id, client_id, trainer_id, training_date, duration_minutes, status, available_places) " +
        $"SELECT id, client_id, trainer_id, training_date, duration_minutes, status, available_places " +
        $"FROM {sourceTable}",
        connection,
        transaction);
    var copiedRows = copyCommand.ExecuteNonQuery();

    using var countCommand = new NpgsqlCommand(
        $"SELECT COUNT(*) FROM {sourceTable}",
        connection,
        transaction);
    var sourceRows = Convert.ToInt32(countCommand.ExecuteScalar());
    if (copiedRows != sourceRows)
    {
        throw new InvalidOperationException(
            $"Копирование таблицы {sourceTable} завершено не полностью: " +
            $"скопировано {copiedRows} из {sourceRows} строк.");
    }

    using var sequenceCommand = new NpgsqlCommand(
        $"SELECT setval(pg_get_serial_sequence('{destinationTable}', 'id'), " +
        $"COALESCE((SELECT MAX(id) FROM {destinationTable}), 1), " +
        $"EXISTS (SELECT 1 FROM {destinationTable}))",
        connection,
        transaction);
    sequenceCommand.ExecuteScalar();
}

static void SynchronizeTrainingsTable(NpgsqlConnection connection, StorageInstance source)
{
    using var transaction = connection.BeginTransaction();
    CopyTrainingsTable(connection, transaction, source);
    if (!AreTrainingsSynchronized(connection, transaction))
    {
        throw new InvalidOperationException(
            "Копии таблицы trainings не совпадают после синхронизации.");
    }
    transaction.Commit();
}

static bool AreTrainingsSynchronized(
    NpgsqlConnection connection,
    NpgsqlTransaction transaction)
{
    using var command = new NpgsqlCommand(
        "SELECT NOT EXISTS (SELECT * FROM trainings EXCEPT SELECT * FROM replica_trainings) AND " +
        "NOT EXISTS (SELECT * FROM replica_trainings EXCEPT SELECT * FROM trainings)",
        connection,
        transaction);
    return (bool)(command.ExecuteScalar() ?? false);
}

static List<Dictionary<string, object?>> ReadTrainingTable(
    NpgsqlConnection connection,
    string table)
{
    using var command = new NpgsqlCommand($"SELECT * FROM {table} ORDER BY id", connection);
    using var reader = command.ExecuteReader();
    var rows = new List<Dictionary<string, object?>>();

    while (reader.Read())
    {
        var row = new Dictionary<string, object?>();
        for (var column = 0; column < reader.FieldCount; column++)
        {
            row.Add(reader.GetName(column), reader.IsDBNull(column) ? null : reader.GetValue(column));
        }
        rows.Add(row);
    }

    return rows;
}

public record BookTrainingRequest(int ClientId, int TrainerId, DateTime DateTime, int Duration);

public record BuyMembershipRequest(
    int ClientId,
    string Type,
    decimal Price,
    bool SimulateError = false);

public record ConsensusVoteRequest(bool Yes);

public record ConsensusProposalRequest(string Value);