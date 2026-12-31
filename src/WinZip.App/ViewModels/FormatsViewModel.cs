using System.Collections.ObjectModel;
using WinZip.App.Infrastructure;
using WinZip.Core;

namespace WinZip.App.ViewModels;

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
            Description = f.Description,
            ExtensionsText = string.Join("   ", f.Extensions),
            SampleFileName = "archive" + f.Extensions[0],
            ActionLabel = "Create & extract",
            IsCreate = true,
            SearchBlob = string.Join(" ", f.Name, f.Description, string.Join(" ", f.Extensions), "create compress pack").ToLowerInvariant(),
        }).ToList();

        _extractAll = FormatRegistry.ExtractOnlyFormats.Select(f => new FormatCardVm
        {
            Name = f.Name,
            Description = f.Description,
            ExtensionsText = string.Join("   ", f.Extensions),
            SampleFileName = "archive" + f.Extensions[0],
            ActionLabel = "Extract only",
            IsCreate = false,
            SearchBlob = string.Join(" ", f.Name, f.Description, string.Join(" ", f.Extensions), "extract open").ToLowerInvariant(),
        }).ToList();

        ApplyFilter();
    }

    public ObservableCollection<FormatCardVm> CreateCards { get; } = [];
    public ObservableCollection<FormatCardVm> ExtractCards { get; } = [];

    public string SummaryText =>
        $"{FormatRegistry.CreateFormats.Count} formats to create  •  {FormatRegistry.ExtractOnlyFormats.Count} more to open  •  {FormatRegistry.All.Count} in total";

    public string EngineLine
    {
        get
        {
            var version = _main.ArchiveService.IsBackendAvailable ? _main.ArchiveService.BackendVersion : "not found";
            return $"Powered by the 7-Zip {version} engine";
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
    public string EmptyMessage => $"No formats match \"{SearchText.Trim()}\".";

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
