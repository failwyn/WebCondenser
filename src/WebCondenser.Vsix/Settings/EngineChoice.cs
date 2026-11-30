using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Extensibility.UI;
using WebCondenser.Engines;

namespace WebCondenser.Vsix.Settings;

// One entry in an engine's version list.
[DataContract]
internal sealed class EngineVersionItem : NotifyPropertyChangedObject
{
    private string _label;

    public EngineVersionItem(string? version, string label)
    {
        Version = version;
        _label = label;
    }

    // Null for the entry that pins nothing.
    public string? Version { get; }

    [DataMember]
    public string Label
    {
        get => _label;
        set => SetProperty(ref _label, value);
    }
}

// One engine's row in the settings window: the versions to pick from and which of them are cached.
[DataContract]
internal sealed class EngineChoice : NotifyPropertyChangedObject
{
    private HashSet<string> _cached = new HashSet<string>(StringComparer.Ordinal);
    private int _selected;
    private bool _canRemove;

    public EngineChoice(EngineKind kind, string name, string hint, Func<EngineChoice, Task> remove)
    {
        Kind = kind;
        Name = name;
        Hint = hint;
        Default = EngineResolver.DefaultVersion(kind);
        RemoveCommand = new AsyncCommand((_, _, _) => remove(this));
        Show(Array.Empty<string>(), Array.Empty<string>(), null);
    }

    public EngineKind Kind { get; }

    public string Name { get; }

    public string Default { get; }

    [DataMember]
    public string Hint { get; }

    [DataMember]
    public ObservableList<EngineVersionItem> Versions { get; } = new ObservableList<EngineVersionItem>();

    [DataMember]
    public int Selected
    {
        get => _selected;
        set
        {
            // A list that is being refilled reports no selection; the one held here stands.
            if (value < 0 || value >= Versions.Count)
            {
                RaiseNotifyPropertyChangedEvent(nameof(Selected));
                return;
            }

            SetProperty(ref _selected, value);
            CanRemove = _cached.Contains(Chosen ?? Default);
        }
    }

    // True when the selected version is in the user's engine cache.
    [DataMember]
    public bool CanRemove
    {
        get => _canRemove;
        private set => SetProperty(ref _canRemove, value);
    }

    [DataMember]
    public IAsyncCommand RemoveCommand { get; }

    // The version to pin; null when the default entry is selected.
    public string? Chosen => _selected >= 0 && _selected < Versions.Count ? Versions[_selected].Version : null;

    private IEnumerable<string> Listed => Versions.Where(v => v.Version != null).Select(v => v.Version!);

    // Adds versions to the list, marks the cached ones and selects one; null selects the default entry.
    public void Show(IEnumerable<string> versions, IEnumerable<string> cached, string? select)
    {
        string? wanted = string.IsNullOrWhiteSpace(select) ? null : select;
        _cached = new HashSet<string>(cached, StringComparer.Ordinal);
        IReadOnlyList<string> all = EngineResolver.NewestFirst(
            Listed.Concat(versions).Concat(_cached).Append(Default).Append(wanted ?? Default).Where(v => !string.IsNullOrWhiteSpace(v)));

        // An entry is labelled before it joins the list: the window misses a change made straight after.
        bool refill = !all.SequenceEqual(Listed);
        if (refill)
        {
            Versions.Clear();
            Versions.Add(new EngineVersionItem(null, LabelOf(null)));
            foreach (string version in all)
            {
                Versions.Add(new EngineVersionItem(version, LabelOf(version)));
            }
        }
        else
        {
            foreach (EngineVersionItem item in Versions)
            {
                item.Label = LabelOf(item.Version);
            }
        }

        int index = wanted == null ? 0 : all.TakeWhile(v => v != wanted).Count() + 1;
        if (refill || index != _selected)
        {
            _selected = index;
            RaiseNotifyPropertyChangedEvent(nameof(Selected));
        }

        CanRemove = _cached.Contains(Chosen ?? Default);
    }

    // Marks the cached versions again, leaving the selection alone.
    public void Mark(IEnumerable<string> cached) => Show(Array.Empty<string>(), cached, Chosen);

    private string LabelOf(string? version)
    {
        bool cached = _cached.Contains(version ?? Default);
        return version != null ? (cached ? version + " (cached)" : version)
            : cached ? $"Default ({Default}, cached)" : $"Default ({Default})";
    }
}
