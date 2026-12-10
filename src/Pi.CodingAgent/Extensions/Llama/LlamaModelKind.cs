using System.Globalization;

namespace Pi.CodingAgent.Extensions.Llama;

/// <summary>TS <c>LlamaModelKind["type"]</c>: where a router model comes from.</summary>
public enum LlamaModelKindType
{
    Preset,
    ModelsDir,
    Cache,
    PresetRepo,
    PresetDraft,
    Unknown,
}

/// <summary>
/// Port of the TS <c>LlamaModelKind</c> discriminated union. A cache entry from a repository a
/// preset loads is a second entry for that preset's files (the same model without the preset's
/// settings, or its draft model). <see cref="Preset"/> is only set for <see cref="LlamaModelKindType.PresetRepo"/>
/// and <see cref="LlamaModelKindType.PresetDraft"/>.
/// </summary>
public sealed record LlamaModelKind(LlamaModelKindType Type, string? Preset = null)
{
    public static LlamaModelKind ForPreset => new(LlamaModelKindType.Preset);

    public static LlamaModelKind ForModelsDir => new(LlamaModelKindType.ModelsDir);

    public static LlamaModelKind ForCache => new(LlamaModelKindType.Cache);

    public static LlamaModelKind ForUnknown => new(LlamaModelKindType.Unknown);

    public static LlamaModelKind ForPresetRepo(string preset) => new(LlamaModelKindType.PresetRepo, preset);

    public static LlamaModelKind ForPresetDraft(string preset) => new(LlamaModelKindType.PresetDraft, preset);
}

/// <summary>A catalog entry with its kind. Port of the TS <c>LlamaCatalogEntry</c>.</summary>
public sealed record LlamaCatalogEntry(LlamaModelInfo Model, LlamaModelKind Kind);

/// <summary>
/// Pure helpers of <c>extensions/llama/model-kind.ts</c>: classify router models, rank and label
/// them, and order <c>/model</c> and <c>/llama</c>.
/// </summary>
public static class LlamaModelKinds
{
    private const string HfRepoFlag = "--hf-repo";
    private const string HfRepoDraftFlag = "--hf-repo-draft";

    private sealed record PresetRepo(string Preset, string Repo);

    /// <summary>Each catalog entry with its kind, in catalog order.</summary>
    public static IReadOnlyList<LlamaCatalogEntry> Classify(IReadOnlyList<LlamaModelInfo> catalog)
    {
        var repos = PresetRepos(catalog, HfRepoFlag);
        var drafts = PresetRepos(catalog, HfRepoDraftFlag);
        return catalog.Select(model => new LlamaCatalogEntry(model, KindOf(model, repos, drafts))).ToList();
    }

    /// <summary>
    /// The router renders each preset option under its long flag name. A preset that is not itself
    /// selectable still claims its repos, so the cache copies are classified against the whole catalog.
    /// </summary>
    private static List<PresetRepo> PresetRepos(IReadOnlyList<LlamaModelInfo> catalog, string flag)
    {
        var repos = new List<PresetRepo>();
        foreach (var model in catalog)
        {
            if (model.Source != "preset")
            {
                continue;
            }

            var args = model.StatusArgs ?? [];
            for (var index = 0; index < args.Count - 1; index++)
            {
                if (args[index] == flag)
                {
                    repos.Add(new PresetRepo(model.Id, args[index + 1].ToLowerInvariant()));
                }
            }
        }

        return repos;
    }

    private static LlamaModelKind KindOf(
        LlamaModelInfo model, IReadOnlyList<PresetRepo> repos, IReadOnlyList<PresetRepo> drafts)
    {
        switch (model.Source)
        {
            case "preset":
                return LlamaModelKind.ForPreset;
            case "models_dir":
                return LlamaModelKind.ForModelsDir;
            case "cache":
            {
                var repo = repos.FirstOrDefault(entry => CacheEntryOf(model.Id, entry.Repo));
                if (repo is not null)
                {
                    return LlamaModelKind.ForPresetRepo(repo.Preset);
                }

                var draft = drafts.FirstOrDefault(entry => CacheEntryOf(model.Id, entry.Repo));
                return draft is not null ? LlamaModelKind.ForPresetDraft(draft.Preset) : LlamaModelKind.ForCache;
            }
            default:
                return LlamaModelKind.ForUnknown;
        }
    }

    /// <summary>
    /// Cache IDs are <c>owner/name:tag</c>. A preset naming no tag lets llama.cpp pick the
    /// quantization, so every cached tag of that repository counts.
    /// </summary>
    private static bool CacheEntryOf(string id, string repo)
    {
        var lower = id.ToLowerInvariant();
        return repo.Contains(':', StringComparison.Ordinal)
            ? lower == repo
            : lower.StartsWith($"{repo}:", StringComparison.Ordinal);
    }

    /// <summary><c>Model.rank</c>: presets and own model files first, then cache entries, then the preset's second entries.</summary>
    public static int Rank(LlamaModelKind kind) => kind.Type switch
    {
        LlamaModelKindType.Preset or LlamaModelKindType.ModelsDir or LlamaModelKindType.Unknown => 0,
        LlamaModelKindType.Cache => 1,
        LlamaModelKindType.PresetRepo => 2,
        LlamaModelKindType.PresetDraft => 3,
        _ => 0,
    };

    /// <summary><c>Model.label</c>: the kind in a few words, naming the preset for its second entries.</summary>
    public static string? Label(LlamaModelKind kind) => kind.Type switch
    {
        LlamaModelKindType.Preset => "preset",
        LlamaModelKindType.ModelsDir => "models-dir",
        LlamaModelKindType.Cache => "hf cache",
        LlamaModelKindType.PresetRepo => $"hf cache · same repo as {kind.Preset}",
        LlamaModelKindType.PresetDraft => $"hf cache · draft for {kind.Preset}",
        _ => null,
    };

    /// <summary>Order of <c>/model</c> and <c>/llama</c>: loaded models first, then by rank, then by ID.</summary>
    public static int Compare(LlamaCatalogEntry left, LlamaCatalogEntry right)
    {
        var loaded = (IsLoaded(right.Model) ? 1 : 0) - (IsLoaded(left.Model) ? 1 : 0);
        if (loaded != 0)
        {
            return loaded;
        }

        var rank = Rank(left.Kind) - Rank(right.Kind);
        return rank != 0
            ? rank
            : CultureInfo.CurrentCulture.CompareInfo.Compare(left.Model.Id, right.Model.Id, CompareOptions.None);
    }

    /// <summary>Loaded or sleeping (llama.cpp's idle state, which the next request wakes from).</summary>
    public static bool IsLoaded(LlamaModelInfo model) =>
        model.StatusValue is LlamaModelStatusValue.Loaded or LlamaModelStatusValue.Sleeping;
}
