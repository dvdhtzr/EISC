using System.Text.Json;
using EI.DraftTrial;

const string Usage = """
    Synthetic drafting trial. Uses only the invented cases built into this program.

    run   --model NAME --output FOLDER --allow-model-calls [--suite guide|fresh|fresh-2] [--port 11434] [--timeout 180]
          Drafts every case with a model already installed in Ollama on this computer.
          Without --allow-model-calls no model is contacted: the prompts are written instead.
    score --run FOLDER [--human-review FILE]
          Scores a finished run, with the file downloaded from its review page if you have one.
    reread --model NAME --output FOLDER --allow-model-calls [--run FOLDER] [--port 11434] [--timeout 180]
          Asks the model whether the records support each sentence labeled by hand,
          and each sentence of a finished run if you name one.
    readers --model NAME --output FOLDER --allow-model-calls [--labeled SUITE,SUITE] [--runs FOLDER,FOLDER]
          Compares several ways of rereading on labeled sentences and finished runs.
    checks [--suite fresh|fresh-2]
          Measures the checks on sentences labeled by hand. Contacts no model.
    """;

try
{
    return args.FirstOrDefault() switch
    {
        "run" => await RunAsync(),
        "score" => await ScoreAsync(),
        "reread" => await RereadAsync(),
        "readers" => await ReadersAsync(),
        "checks" => Checks(Option("--suite") ?? TrialSuite.Fresh2),
        _ => Fail(Usage)
    };
}
catch (Exception error) when (error is InvalidOperationException or ModelFailedException
    or IOException or JsonException or ArgumentException or FormatException or OperationCanceledException)
{
    return Fail(error.Message);
}

string? Option(string name)
{
    var index = Array.IndexOf(args, name);
    return index < 0 ? null : index + 1 < args.Length && !args[index + 1].StartsWith("--", StringComparison.Ordinal)
        ? args[index + 1] : throw new ArgumentException(name + " needs a value.");
}

string Required(string name) => Option(name) ?? throw new ArgumentException(name + " is required.");

static int Fail(string message)
{
    Console.Error.WriteLine(message);
    return 2;
}

static int Checks(string suite)
{
    Console.Write(Marking.Summary(Marking.MeasureChecks(suite)));
    return 0;
}

async Task<int> RunAsync()
{
    var suite = Option("--suite") ?? TrialSuite.Guide;
    var cases = TrialSuite.Cases(suite);
    var output = NewFolder();

    if (!args.Contains("--allow-model-calls"))
    {
        foreach (var item in cases)
        {
            var (system, user, _) = TrialSuite.Prompt(item);
            await File.WriteAllTextAsync(Path.Combine(output, item.Id + ".prompt.txt"), system + "\n\n---\n\n" + user);
        }
        Console.WriteLine("AI is OFF. Wrote the prompts and contacted no model.");
        return 0;
    }

    using var stop = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
    using var model = Connect();

    var file = Path.Combine(output, "run.json");
    var run = await Trial.RunAsync(model, Required("--model"), Console.WriteLine, stop.Token,
        partial => File.WriteAllTextAsync(file, JsonSerializer.Serialize(partial, Trial.Json)), suite);
    await File.WriteAllTextAsync(file, JsonSerializer.Serialize(run, Trial.Json));
    await WriteAsync(output, run, null);
    return stop.IsCancellationRequested ? 1 : 0;
}

async Task<int> ScoreAsync()
{
    var folder = Path.GetFullPath(Required("--run"));
    var run = JsonSerializer.Deserialize<TrialRun>(
        await File.ReadAllTextAsync(Path.Combine(folder, "run.json")), Trial.Json)!;
    var reviews = Option("--human-review") is { } path
        ? JsonSerializer.Deserialize<HumanReview[]>(await File.ReadAllTextAsync(path), Trial.Json)
        : null;
    await WriteAsync(folder, run, reviews);
    return 0;
}

async Task<int> RereadAsync()
{
    var name = Required("--model");
    var output = NewFolder();
    var items = Rereading.Labeled();
    if (Option("--run") is { } folder)
    {
        var run = JsonSerializer.Deserialize<TrialRun>(
            await File.ReadAllTextAsync(Path.Combine(folder, "run.json")), Trial.Json)!;
        items = [.. items, .. Rereading.Drafted(run)];
    }
    if (!args.Contains("--allow-model-calls"))
    {
        Console.WriteLine($"AI is OFF. {items.Count} sentences are ready and no model was contacted.");
        return 0;
    }

    using var stop = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
    using var model = Connect();
    var answers = await Rereading.RunAsync(model, name, items, Console.WriteLine, stop.Token);
    var summary = Rereading.Summary(name, answers);
    await File.WriteAllTextAsync(Path.Combine(output, "reread.json"), JsonSerializer.Serialize(answers, Trial.Json));
    await File.WriteAllTextAsync(Path.Combine(output, "summary.txt"), summary);
    Console.Write(summary);
    return stop.IsCancellationRequested ? 1 : 0;
}

async Task<int> ReadersAsync()
{
    var name = Required("--model");
    var output = NewFolder();
    var items = new List<RereadItem>();
    if (Option("--labeled") is { } suites) items.AddRange(Rereading.Labeled(suites.Split(',')));
    foreach (var folder in Option("--runs")?.Split(',') ?? [])
        items.AddRange(Rereading.Drafted(JsonSerializer.Deserialize<TrialRun>(
            await File.ReadAllTextAsync(Path.Combine(folder, "run.json")), Trial.Json)!));
    if (items.Count == 0) throw new ArgumentException("Name --labeled suites, --runs folders, or both.");
    if (!args.Contains("--allow-model-calls"))
    {
        Console.WriteLine($"AI is OFF. {items.Count} sentences are ready and no model was contacted.");
        return 0;
    }

    using var stop = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
    using var model = Connect();
    var results = await Readers.RunAsync(model, name, items, Console.WriteLine, stop.Token);
    var summary = Readers.Summary(name, results);
    await File.WriteAllTextAsync(Path.Combine(output, "readers.json"), JsonSerializer.Serialize(results, Trial.Json));
    await File.WriteAllTextAsync(Path.Combine(output, "summary.txt"), summary);
    Console.Write(summary);
    return stop.IsCancellationRequested ? 1 : 0;
}

string NewFolder()
{
    var output = Path.GetFullPath(Required("--output"));
    if (Directory.Exists(output) && Directory.EnumerateFileSystemEntries(output).Any())
        throw new ArgumentException("The output folder is not empty: " + output);
    Directory.CreateDirectory(output);
    return output;
}

LocalOllama Connect() => new(int.Parse(Option("--port") ?? "11434"),
    TimeSpan.FromSeconds(int.Parse(Option("--timeout") ?? "180")));

static async Task WriteAsync(string folder, TrialRun run, HumanReview[]? reviews)
{
    string summary, json;
    if (TrialSuite.IsMarked(run.Suite))
    {
        if (reviews is not null) throw new ArgumentException("The fresh cases are marked by rules, not by a review file.");
        var mark = Marking.Mark(run);
        (summary, json) = (Marking.Summary(mark), JsonSerializer.Serialize(mark, Trial.Json));
    }
    else
    {
        var score = Trial.Score(run, reviews);
        (summary, json) = (Trial.Summary(score), JsonSerializer.Serialize(score, Trial.Json));
    }
    await File.WriteAllTextAsync(Path.Combine(folder, "score.json"), json);
    await File.WriteAllTextAsync(Path.Combine(folder, "summary.txt"), summary);
    await File.WriteAllTextAsync(Path.Combine(folder, "review.html"), Trial.ReviewPage(run));
    Console.WriteLine();
    Console.Write(summary);
    Console.WriteLine("Review page: " + Path.Combine(folder, "review.html"));
}
