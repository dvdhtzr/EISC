using System.Text.Json;
using EI.DraftTrial;

const string Usage = """
    Synthetic drafting trial. Uses only the invented cases built into this program.

    run   --model NAME --output FOLDER --allow-model-calls [--port 11434] [--timeout 180]
          Drafts every case with a model already installed in Ollama on this computer.
          Without --allow-model-calls no model is contacted: the prompts are written instead.
    score --run FOLDER [--human-review FILE]
          Scores a finished run, with the file downloaded from its review page if you have one.
    """;

try
{
    return args.FirstOrDefault() switch
    {
        "run" => await RunAsync(),
        "score" => await ScoreAsync(),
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

async Task<int> RunAsync()
{
    var output = Path.GetFullPath(Required("--output"));
    if (Directory.Exists(output) && Directory.EnumerateFileSystemEntries(output).Any())
        throw new ArgumentException("The output folder is not empty: " + output);
    Directory.CreateDirectory(output);

    if (!args.Contains("--allow-model-calls"))
    {
        foreach (var item in TrialSuite.Cases())
        {
            var (system, user, _) = TrialSuite.Prompt(item);
            await File.WriteAllTextAsync(Path.Combine(output, item.Id + ".prompt.txt"), system + "\n\n---\n\n" + user);
        }
        Console.WriteLine("AI is OFF. Wrote the prompts and contacted no model.");
        return 0;
    }

    using var stop = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
    using var model = new LocalOllama(int.Parse(Option("--port") ?? "11434"),
        TimeSpan.FromSeconds(int.Parse(Option("--timeout") ?? "180")));

    var file = Path.Combine(output, "run.json");
    var run = await Trial.RunAsync(model, Required("--model"), Console.WriteLine, stop.Token,
        partial => File.WriteAllTextAsync(file, JsonSerializer.Serialize(partial, Trial.Json)));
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

static async Task WriteAsync(string folder, TrialRun run, HumanReview[]? reviews)
{
    var score = Trial.Score(run, reviews);
    var summary = Trial.Summary(score);
    await File.WriteAllTextAsync(Path.Combine(folder, "score.json"), JsonSerializer.Serialize(score, Trial.Json));
    await File.WriteAllTextAsync(Path.Combine(folder, "summary.txt"), summary);
    await File.WriteAllTextAsync(Path.Combine(folder, "review.html"), Trial.ReviewPage(run));
    Console.WriteLine();
    Console.Write(summary);
    Console.WriteLine("Review page: " + Path.Combine(folder, "review.html"));
}
