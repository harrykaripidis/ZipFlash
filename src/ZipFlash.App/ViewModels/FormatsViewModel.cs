using System.Collections.ObjectModel;
using ZipFlash.App.Infrastructure;
using ZipFlash.Core;

namespace ZipFlash.App.ViewModels;

public sealed class FormatCardVm
{
    public string Name { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public string ExtensionsText { get; init; } = string.Empty;
    public string SampleFileName { get; init; } = "archive.zip";
    public string ActionLabel { get; init; } = string.Empty;
    public bool IsCreate { get; init; }
    public string SearchBlob { get; init; } = string.Empty;
}

public sealed class FormatsViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly List<FormatCardVm> _createAll;
    private readonly List<FormatCardVm> _extractAll;
    private string _searchText = string.Empty;

    public FormatsViewModel(MainViewModel main)
    {
        _main = main;

        _createAll = FormatRegistry.CreateFormats.Select(f => new FormatCardVm
        {
            Name = f.Name,
            Description = Loc.T("L.Format." + f.Id + ".Desc", f.Description),
            ExtensionsText = string.Join("   ", f.Extensions),
            SampleFileName = "archive" + f.Extensions[0],
            ActionLabel = Loc.T("L.Formats.ActionCreateExtract"),
            IsCreate = true,
            SearchBlob = string.Join(" ", f.Name, Loc.T("L.Format." + f.Id + ".Desc", f.Description), f.Description,
                string.Join(" ", f.Extensions), Loc.T("L.Formats.SearchKeysCreate")).ToLowerInvariant(),
        }).ToList();

        _extractAll = FormatRegistry.ExtractOnlyFormats.Select(f => new FormatCardVm
        {
            Name = f.Name,
            Description = Loc.T("L.Format." + f.Id + ".Desc", f.Description),
            ExtensionsText = string.Join("   ", f.Extensions),
            SampleFileName = "archive" + f.Extensions[0],
            ActionLabel = Loc.T("L.Formats.ActionExtractOnly"),
            IsCreate = false,
            SearchBlob = string.Join(" ", f.Name, Loc.T("L.Format." + f.Id + ".Desc", f.Description), f.Description,
                string.Join(" ", f.Extensions), Loc.T("L.Formats.SearchKeysExtract")).ToLowerInvariant(),
        }).ToList();

        ApplyFilter();
    }

    public ObservableCollection<FormatCardVm> CreateCards { get; } = [];
    public ObservableCollection<FormatCardVm> ExtractCards { get; } = [];

    public string SummaryText =>
        Loc.F("L.Formats.Summary", FormatRegistry.CreateFormats.Count, FormatRegistry.ExtractOnlyFormats.Count, FormatRegistry.All.Count);

    public string EngineLine
    {
        get
        {
            var version = _main.ArchiveService.IsBackendAvailable ? _main.ArchiveService.BackendVersion : Loc.T("L.Formats.EngineMissing");
            return Loc.F("L.Formats.EngineLine", version);
        }
    }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (!SetProperty(ref _searchText, value)) return;
            ApplyFilter();
        }
    }

    public bool HasResults => CreateCards.Count + ExtractCards.Count > 0;
    public bool HasCreateResults => CreateCards.Count > 0;
    public bool HasExtractResults => ExtractCards.Count > 0;
    public string EmptyMessage => Loc.F("L.Formats.EmptyMessage", SearchText.Trim());

    private void ApplyFilter()
    {
        var query = SearchText.Trim().ToLowerInvariant();
        bool Matches(FormatCardVm card) => query.Length == 0 || card.SearchBlob.Contains(query, StringComparison.Ordinal);

        CreateCards.Clear();
        foreach (var card in _createAll.Where(Matches)) CreateCards.Add(card);
        ExtractCards.Clear();
        foreach (var card in _extractAll.Where(Matches)) ExtractCards.Add(card);

        OnPropertiesChanged(nameof(HasResults), nameof(HasCreateResults), nameof(HasExtractResults), nameof(EmptyMessage));
    }
}
