using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using MeuSecretario.Application.Jobs;
using MeuSecretario.Application.Whatsapp;
using MeuSecretario.Domain.Jobs;
using MeuSecretario.Domain.Whatsapp;
using MeuSecretario.Infrastructure.Whatsapp;
using MeuSecretario.UnitTests.TestSupport;
using Microsoft.Extensions.Time.Testing;

namespace MeuSecretario.UnitTests.Application.Whatsapp;

/// <summary>Cenários do harness da 012d (tests/Fixtures/whatsapp_harness_sections/012d_*): o handler real do Flask com intenções e check-in reais.</summary>
internal static class BillsScenarios
{
    private static readonly JsonElement Root = Load();

    public static DateOnly DefaultToday => DateOnly.Parse(Root.GetProperty("today").GetString()!, CultureInfo.InvariantCulture);

    public static IEnumerable<JsonElement> All => Root.GetProperty("scenarios").EnumerateArray();

    private static JsonElement Load()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "whatsapp-fixedbills-scenarios.json");
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        return document.RootElement.Clone();
    }
}

internal static class ScenarioJson
{
    public static DateOnly Day(string text) => DateOnly.ParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static decimal? Money(JsonElement value) => value.ValueKind == JsonValueKind.Null ? null : value.GetDecimal();

    public static string? Text(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    public static int? Number(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetInt32() : null;

    public static IEnumerable<JsonElement> Items(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : [];
}

/// <summary>Leituras roteirizadas: cada consulta grava o mesmo rótulo que o banco simulado do harness em Python.</summary>
internal sealed class ScriptedFixedBillsReader(JsonElement config, List<string> calls) : IWhatsAppFixedBillsReader
{
    private void Fail(string kind)
    {
        if (ScenarioJson.Text(config, "db_fail") == kind)
        {
            throw new InvalidOperationException("banco indisponivel");
        }
    }

    // Desvio 288: os cenários destas consultas saíram da paridade; o comportamento novo é testado contra o banco.
    public Task<IReadOnlyList<FixedExpense>> ListFixedExpensesAsync(int userId, DateOnly firstDay, DateOnly lastDay, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<CatalogBill>> ListCatalogAsync(int userId, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<IReadOnlyList<OverdueBill>> ListOverdueBillsAsync(int userId, DateOnly today, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<DueInvoice>> ListOverdueInvoicesAsync(int userId, DateOnly today, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<DueBill>> ListDueBillsAsync(int userId, DateOnly first, DateOnly last, CancellationToken cancellationToken)
    {
        // As fixtures do Flask descrevem um ou dois trechos por dia do mês (get_vencimentos_periodo). A consulta de verdade agora é uma só
        // (desvio 280); o rig registra e responde no formato antigo para manter os cenários de paridade.
        (string Kind, int? From, int? To, int Month, int Year)[] slices = first.Month != last.Month
            ? [("first", first.Day, null, first.Month, first.Year), ("second", null, last.Day, last.Month, last.Year)]
            : [("single", first.Day, last.Day, first.Month, first.Year)];

        var result = new List<DueBill>();
        foreach (var (kind, dayFrom, dayTo, month, year) in slices)
        {
            var from = dayFrom?.ToString(CultureInfo.InvariantCulture) ?? "-";
            var to = dayTo?.ToString(CultureInfo.InvariantCulture) ?? "-";
            calls.Add($"vencimentos:{kind}:{from}:{to}:{month}/{year}");
            Fail("vencimentos");

            var rows = config.TryGetProperty("due_bills", out var due) && due.TryGetProperty(kind, out var list) ? list.EnumerateArray() : [];
            result.AddRange(rows.Select(r => new DueBill(
                r.GetProperty("descricao").GetString()!, ScenarioJson.Money(r.GetProperty("valor_previsto")), r.GetProperty("dia_execucao").GetInt32(),
                r.GetProperty("nome_grupo").GetString()!)));
        }

        return Task.FromResult<IReadOnlyList<DueBill>>(result);
    }

    public Task<IReadOnlyList<DueInvoice>> ListDueInvoicesAsync(int userId, DateOnly first, DateOnly last, CancellationToken cancellationToken)
    {
        calls.Add($"faturas:{ScenarioJson.Iso(first)}:{ScenarioJson.Iso(last)}");
        return Task.FromResult<IReadOnlyList<DueInvoice>>([.. ScenarioJson.Items(config, "due_invoices").Select(i => new DueInvoice(
            i.GetProperty("nome_conta").GetString()!, ScenarioJson.Day(i.GetProperty("data_vencimento").GetString()!), ScenarioJson.Money(i.GetProperty("valor_fatura")) ?? 0m))]);
    }
}

/// <summary>Rotinas de execução que só registram o pedido, com os mesmos rótulos do <c>create_transaction</c> do harness.</summary>
internal sealed class RecordingExecutor(JsonElement config, List<string> calls) : IScheduleExecutor
{
    public List<ScheduleExecutionRequest> Requests { get; } = [];

    public Task<ScheduleExecutionOutcome> ExecuteAsync(ScheduleExecutionRequest request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        calls.Add($"create_transaction:ag={request.ScheduleId.ToString(CultureInfo.InvariantCulture)}:data={ScenarioJson.Iso(request.Date)}");
        calls.Add("finance_service.create_transaction");

        if (config.TryGetProperty("returns", out var returns) && returns.TryGetProperty("finance_service.create_transaction", out var scripted)
            && scripted.ValueKind == JsonValueKind.Object && scripted.TryGetProperty("__raise__", out var message))
        {
            throw new InvalidOperationException(message.GetString());
        }

        return Task.FromResult<ScheduleExecutionOutcome>(new ScheduleExecutionOutcome.Posted(1, "x", 1m, null));
    }
}

internal sealed class NullCheckinDiagnostics : ICheckinDiagnostics
{
    public List<string> Failures { get; } = [];

    public void ReplyFailed(string errorType) => Failures.Add(errorType);
}

/// <summary>Pipeline (check-in e intenções da 012d reais) sobre o mundo simulado de um cenário.</summary>
internal sealed class BillsRig
{
    public BillsRig(JsonElement scenarioConfig)
    {
        var userExists = !scenarioConfig.TryGetProperty("user", out var user) || user.GetBoolean();
        var today = ScenarioJson.Text(scenarioConfig, "today") is { } text ? ScenarioJson.Day(text) : BillsScenarios.DefaultToday;
        var clock = new FinanceClock(today);

        Cache = new InMemoryCache(new FakeTimeProvider());
        Llm = new LabelledLlm(scenarioConfig, Calls);
        var reader = new ScriptedFixedBillsReader(scenarioConfig, Calls);
        Executor = new RecordingExecutor(scenarioConfig, Calls);
        var session = new CheckinSessionState(Cache);

        var steps = new List<IWhatsAppStep>
        {
            new CheckinStep(session, new CheckinResponder(new CheckinDialogStore(Cache, session), Executor, InvoicePayer.None(clock), clock, Diagnostics)),
        };
        var intents = new List<IWhatsAppIntent>
        {
            new HelpIntent(),
            new FixedBillsIntent(reader, clock),
            new AllBillsIntent(reader),
            new DueTodayIntent(reader, clock),
            new DueTomorrowIntent(reader, clock),
            new DueWeekIntent(reader, clock),
            new OverdueIntent(reader, clock),
        };

        UseCase = new HandleWhatsAppMessage(new FakeUsers(userExists, Calls), steps, new IntentClassifier(Llm), new IntentRouter(intents, new NullDiagnostics()));
    }

    public List<string> Calls { get; } = [];

    public InMemoryCache Cache { get; }

    public LabelledLlm Llm { get; }

    public RecordingExecutor Executor { get; }

    public NullCheckinDiagnostics Diagnostics { get; } = new();

    public HandleWhatsAppMessage UseCase { get; }

    public Task<string> SendAsync(string text, string rawNumber) =>
        UseCase.ExecuteAsync(new WebhookInput(text, rawNumber, null), CancellationToken.None);

    public async Task SeedAsync(string key, JsonNode? value) =>
        await Cache.SetJsonAsync(key, value, TimeSpan.FromSeconds(300));
}
