using BitDo.Devices;
using System.IO;
using System.Text.Json;
using System.Windows;
using Microsoft.Win32;

namespace BitDo.Manager;

public partial class MainWindow
{
    private ActionSettings library = new("", [], []);
    private bool libraryFailed;
    private readonly Dictionary<string, KeyboardDraft> drafts = [];
    private readonly Dictionary<string, KeyboardState> pendingHardware = [];
    private readonly KeyboardDraft directDraft = new();
    private string? localName, lastLocal;
    private bool selectingSource;
    private bool HasDraft(string name) => drafts.GetValueOrDefault(name)?.Changes.Count > 0 ||
        pendingHardware.ContainsKey(name) || windowsEdits.ContainsKey(name);

    private bool ConfirmDraftExit() => !IsLoaded || !library.Profiles.Any(HasDraft) && directDraft.Changes.Count == 0 ||
        MessageBox.Show(this, T("Есть несохранённые изменения. Выйти без сохранения?", "Discard unsaved changes and exit?"),
            Title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;

    private KeyboardState? EditorState => localName is string name ?
        pendingHardware.GetValueOrDefault(name) ?? library.Hardware[name] : DisplayedProfile;

    private void AcceptDevice(KeyboardState verified) => directDraft.Accept(verified);

    private bool SetEditorContext()
    {
        if (localName == null)
        {
            LayoutView.draft = directDraft;
            return LayoutView.SetContext(ui, device, state, busy, settings.ExternalCollapsed, Status.Text, bluetooth, CachedProfile?.State);
        }
        if (!drafts.TryGetValue(localName, out var draft)) drafts[localName] = draft = new() { Local = true };
        LayoutView.draft = draft;
        LayoutView.SetContext(ui, null, EditorState, false, settings.ExternalCollapsed, localName, null, null);
        return false;
    }

    private static bool ProfileError(Exception ex) => StorageError(ex) ||
        ex is JsonException or ArgumentException or FormatException or NotSupportedException;

    private void SetupLibrary(bool load)
    {
        if (load)
        {
            try
            {
                var data = actionStore.LoadLibrary();
                if (data != null) library = data;
            }
            catch (Exception ex) when (ProfileError(ex))
            {
                libraryFailed = true;
                Profiles.Feedback.Text = T("Не удалось открыть Unified.json. Запись отключена. ", "Cannot open Unified.json. Saving disabled. ") + ex.Message;
            }
        }
        Profiles.Changed += RefreshCard;
        Profiles.Bind(library, null);
        lastLocal = library.Profiles.OrderByDescending(n => library.Modified[n]).FirstOrDefault();
        Profiles.CreateButton.Click += (_, _) => GuardProfile(CreateLocal);
        Profiles.ApplyUsb.Click += async (_, _) => { if (Profiles.Selected is string name) await WriteProfileAsync(name); };
        Profiles.Edit.Click += (_, _) => OpenLocal(Profiles.Selected);
        Profiles.Default.Click += (_, _) => GuardProfile(() =>
            Store(library with { BaseProfile = Profiles.Default.IsChecked == true ? Profiles.Selected : null }, Profiles.Selected));
        Profiles.AddApp.Click += (_, _) => GuardProfile(() =>
        {
            var picker = new OpenFileDialog { Filter = "Windows|*.exe" };
            if (Profiles.Selected is not string name || picker.ShowDialog(this) != true) return;
            var linked = library.Apps.FirstOrDefault(a => a.Path.Equals(picker.FileName, StringComparison.OrdinalIgnoreCase));
            if (linked != null && !Ask(T("Перенести привязку из профиля ", "Move link from ") + linked.Profile + "?")) return;
            Store(library with { Apps = [.. library.Apps.Where(a => a != linked), new(picker.FileName, name)] }, name);
        });
        Profiles.RemoveApp.Click += (_, _) => GuardProfile(() =>
            Store(library with { Apps = library.Apps.Where(a => a.Path != Profiles.Applications.SelectedItem as string).ToArray() }, Profiles.Selected));
        Profiles.Activate.Click += (_, _) =>
        {
            if (Profiles.Selected is not string name) return;
            ResetBindings();
            bool enable = !runActions || software.Settings.Active != name;
            ApplyActions(library with { Active = name }, enable, captureLayers);
            RefreshCard();
        };
        Profiles.Delete.Click += (_, _) => GuardProfile(DeleteLocal);
        Profiles.Export.Click += (_, _) => GuardProfile(ExportLocal);
        Profiles.ImportFile.Click += (_, _) => GuardProfile(ImportLocal);
        Backups.ToProfile.Click += async (_, _) =>
        {
            if (Backups.Selected is not { Copy: { } copy } entry) return;
            try
            {
                var source = await BackupFile.OpenVerifiedAsync(entry.Path, copy, lifetime.Token);
                if (Backups.Selected != entry || !Backups.IsVisible) return;
                Navigate(LibraryButton, new());
                Profiles.Start(source.State, history: true);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) when (ProfileError(ex)) { MessageBox.Show(this, ex.Message); }
        };
        SourcePicker.SelectionChanged += (_, _) =>
        {
            if (selectingSource || SourcePicker.SelectedIndex < 0) return;
            if (SourcePicker.SelectedIndex > library.Profiles.Length) { NewLocal(); return; }
            localName = SourcePicker.SelectedIndex == 0 ? null : library.Profiles[SourcePicker.SelectedIndex - 1];
            if (localName != null) lastLocal = localName;
            Render();
        };
        SaveLocal.Click += (_, _) => GuardProfile(() =>
        {
            if (localName is string name) SaveProfile(name);
            else NewLocal();
        });
        ApplyLocal.Click += async (_, _) => { if (localName is string name) await WriteProfileAsync(name); };
        SetupWindowsEditor();
    }

    private void NewLocal()
    {
        Navigate(ProfilesButton, new());
        Profiles.Start(state);
    }

    private void OpenLocal(string? name)
    {
        if (name == null) return;
        lastLocal = localName = name;
        Navigate(AssignmentsButton, new());
    }

    private bool Ask(string text) => MessageBox.Show(this, text, Title, MessageBoxButton.YesNo,
        MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;

    private void GuardProfile(Action action)
    {
        try
        {
            if (libraryFailed || writing) throw new InvalidDataException(T("Запись недоступна", "Saving unavailable"));
            action();
        }
        catch (Exception ex) when (ProfileError(ex))
        {
            RefreshCard();
            var message = T("Изменения не сохранены. ", "Changes not saved. ") + ex.Message;
            if (Profiles.IsVisible) Profiles.Feedback.Text = message;
            else MessageBox.Show(this, message);
        }
    }

    private void Store(ActionSettings next, string? selected, Action? afterSave = null)
    {
        actionStore.Save(next);
        library = next;
        afterSave?.Invoke();
        ResetBindings();
        if (runActions)
        {
            string active = software.Settings.Active;
            ApplyActions(next with { Active = next.Profiles.Contains(active) ? active : next.Active },
                next.Profiles.Contains(active), captureLayers);
        }
        Profiles.Bind(next, selected);
        Render();
        Profiles.Feedback.Text = T("Сохранено на компьютере", "Saved on this computer");
    }

    private void CreateLocal()
    {
        string name = LocalProfile.ValidName(Profiles.ProfileName.Text) ?? throw new InvalidDataException("Name");
        if (Profiles.Original is string original)
        {
            bool rename = Profiles.Renaming;
            if (rename && library.Profiles.Any(HasDraft))
                throw new InvalidDataException(T("Сначала сохраните черновики.", "Save drafts first."));
            var changed = (library with { Active = original }).ChangeName(name, !rename);
            Store(changed with { Active = rename && library.Active == original ? name : library.Active }, name, () =>
            {
                if (!rename) return;
                if (localName == original) localName = name;
                if (lastLocal == original) lastLocal = name;
                drafts.Remove(original);
            });
            return;
        }
        var snapshot = Profiles.FromCurrent.IsChecked == true ? Profiles.Source : null;
        var hardware = new KeyboardState(name, snapshot?.Locks ?? 0, snapshot?.Assignments ?? [],
            snapshot?.MacroKeys ?? [], null, null) { MacroData = snapshot?.MacroData };
        AddLocal(name, hardware, [], new());
    }

    private void AddLocal(string name, KeyboardState hardware, Rule[] rules, WheelOptions wheelOptions)
    {
        if (library.Profiles.Contains(name, StringComparer.OrdinalIgnoreCase)) throw new InvalidDataException("Duplicate profile");
        Store(library with
        {
            Active = library.Profiles.Length == 0 ? name : library.Active,
            Profiles = [.. library.Profiles, name],
            Hardware = new(library.Hardware) { [name] = hardware },
            Wheels = new(library.Wheels) { [name] = wheelOptions },
            Modified = new(library.Modified) { [name] = DateTimeOffset.Now },
            Rules = [.. library.Rules, .. rules]
        }, name);
        lastLocal = name;
    }

    private void DeleteLocal()
    {
        if (Profiles.Selected is not string name || !Ask(T("Удалить профиль и его черновик? ", "Delete profile and draft? ") + name)) return;
        var names = library.Profiles.Where(p => p != name).ToArray();
        var next = library with
        {
            Profiles = names, Active = library.Active == name ? names.FirstOrDefault() ?? "" : library.Active,
            BaseProfile = library.BaseProfile == name ? null : library.BaseProfile,
            Rules = library.Rules.Where(r => r.Profile != name).ToArray(),
            Apps = library.Apps.Where(a => a.Profile != name).ToArray(),
            Hardware = new(library.Hardware), Wheels = new(library.Wheels), Modified = new(library.Modified)
        };
        next.Hardware.Remove(name);
        next.Wheels.Remove(name);
        next.Modified.Remove(name);
        Store(next, null, () =>
        {
            if (localName == name) localName = null;
            if (lastLocal == name) lastLocal = null;
            DiscardLocal(name);
        });
    }

    private void ExportLocal()
    {
        if (Profiles.Selected is not string name) return;
        var dialog = new SaveFileDialog { Filter = "Manager|*.unified.json", DefaultExt = ".unified.json" };
        if (dialog.ShowDialog(this) != true) return;
        if (actionStore.IsLibraryPath(dialog.FileName))
            throw new InvalidDataException(T("Выберите другой файл для экспорта.", "Choose another export file."));
        var single = new ActionSettings(name, [name], library.Rules.Where(r => r.Profile == name).ToArray())
        {
            Hardware = new() { [name] = library.Hardware[name] }, Wheels = new() { [name] = library.WheelFor(name) },
            Modified = new() { [name] = library.Modified[name] }
        };
        new ActionStore(dialog.FileName).Save(single);
    }

    private void ImportLocal()
    {
        var dialog = new OpenFileDialog { Filter = "Manager|*.unified.json" };
        if (dialog.ShowDialog(this) != true) return;
        var data = new ActionStore(dialog.FileName).LoadLibrary();
        if (data == null || data.Profiles.Length != 1) throw new InvalidDataException("Expected one profile");
        if (!Ask(T("Доверяете файлу? Действия Windows могут запускать команды.", "Trust this file? Windows actions can run commands."))) return;
        AddLocal(data.Active, data.Hardware[data.Active], data.Rules, data.WheelFor(data.Active));
    }

    private void RefreshCard()
    {
        Profiles.Refresh(ui, MultipleKeyboards || busy ? null : state, library, runActions ? software.Settings.Active : null,
            Profiles.Selected is string name ? ApplyReason(name) : null);
    }

    private string? ApplyReason(string name)
    {
        var target = library.Hardware[name];
        if (HasDraft(name)) return T("Сначала сохраните черновик.", "Save your draft first.");
        if (target.MacroKeys.Count > 0 || state?.MacroKeys.Count > 0)
            return T("Макросы записываются отдельно. Полная замена недоступна.", "Macros require separate writes. Full replacement unavailable.");
        if (!UsbReady || usb!.NeedsRecovery || suspended || resumePending)
            return T("Нужна одна Retro 108 по USB с именованным профилем, прошивкой 1.15 и без незавершённых операций.",
                "Connect one USB Retro 108 with firmware 1.15, a named profile and no pending recovery.");
        try
        {
            var changes = UsbSettings.PlanLocal(device!, state!, target);
            return changes.Length == 0 ? T("Настройки совпадают", "Settings match") : null;
        }
        catch (InvalidDataException)
        {
            return T("Проверьте назначения K1–K8 и неподдерживаемые действия.", "Check K1–K8 and unsupported mappings.");
        }
    }
}
