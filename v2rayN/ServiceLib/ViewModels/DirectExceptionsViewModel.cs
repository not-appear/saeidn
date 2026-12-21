namespace ServiceLib.ViewModels;

// SaeidN S21: «استثناهای مستقیم» editor — one domain or IP per line, add /
// edit / delete freely, saved to guiNConfig.json (so backup/restore keeps
// the list). Invalid lines are named and block the save; nothing is
// silently dropped. The status bar reloads the core after a save, so a new
// entry applies at once in every mode (Iran preset on/off, any routing).
public partial class DirectExceptionsViewModel : MyReactiveObject, ICloseable
{
    public event EventHandler? RequestClose;

    [Reactive]
    public partial string EntriesText { get; set; }

    [Reactive]
    public partial string ErrorText { get; set; }

    public ReactiveCommand<RxVoid, RxVoid> SaveCmd { get; }

    public bool IsModified { get; set; }

    public DirectExceptionsViewModel()
    {
        _config = ConfigTextHandler.Config;
        EntriesText = string.Join(Environment.NewLine,
            DirectExceptionsLogic.Parse(_config.DirectExceptionsItem?.Entries).Texts);
        ErrorText = string.Empty;
        SaveCmd = ReactiveCommand.CreateFromTask(SaveAsync);
    }

    private async Task SaveAsync()
    {
        var parsed = DirectExceptionsLogic.ParseText(EntriesText);
        if (!parsed.IsValid)
        {
            ErrorText = "این موارد درست نیستند، اصلاح یا حذفشان کنید: "
                        + string.Join("، ", parsed.Invalid);
            return;
        }
        _config.DirectExceptionsItem ??= new DirectExceptionsItem();
        _config.DirectExceptionsItem.Entries = parsed.Texts;
        await ConfigTextHandler.SaveConfig();
        IsModified = true;
        RequestClose?.Invoke(this, EventArgs.Empty);
    }
}
