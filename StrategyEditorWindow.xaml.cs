using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ZapretControl.Core;

namespace ZapretControl;

public partial class StrategyEditorWindow : Window
{
    private readonly ZapretEnvironment _env;
    private readonly StrategyProfile _profile;
    private readonly ObservableCollection<StrategyInstance> _instances = new();

    private List<string> _globalArguments = new();
    private StrategyInstance? _current;
    private bool _loading;

    public StrategyEditorWindow(ZapretEnvironment env, StrategyProfile profile)
    {
        InitializeComponent();

        _env = env;
        _profile = profile;
        FileNameText.Text = profile.FileName;
        Title = $"ZAPRET//CTRL — редактор: {profile.Name}";

        _globalArguments = profile.GlobalArguments.ToList();
        foreach (var instance in profile.Instances)
            _instances.Add(Clone(instance));

        InstancesList.ItemsSource = _instances;
        GlobalBox.Text = string.Join(" ", _globalArguments);

        _loading = true;
        if (_instances.Count > 0)
            InstancesList.SelectedIndex = 0;
        _loading = false;

        _current = _instances.FirstOrDefault();
        LoadCurrent();
        UpdatePreview();
    }

    private static StrategyInstance Clone(StrategyInstance source) => new()
    {
        Name = source.Name,
        Filters = source.Filters,
        Extra = source.Extra,
        Payload = source.Payload,
        Actions = source.Actions,
        RawArgs = source.RawArgs,
        Arguments = source.Arguments.ToList(),
        ExtraArgs = source.ExtraArgs.ToList(),
        IsGlobalSegment = source.IsGlobalSegment
    };

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState != MouseButtonState.Pressed)
            return;

        try
        {
            DragMove();
        }
        catch
        {
            // DragMove может бросить исключение при отпущенной кнопке.
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void Field_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading || _current is null)
            return;

        if (_current.IsGlobalSegment)
        {
            _current.RawArgs = GlobalSegmentBox.Text;
            _current.Arguments = StrategyParser.Tokenize(GlobalSegmentBox.Text);
        }
        else
        {
            _current.Name = NameBox.Text.Trim();
            _current.Filters = FiltersBox.Text.Trim();
            _current.Extra = ExtraBox.Text.Trim();
            _current.Payload = PayloadBox.Text.Trim();
            _current.Actions = ActionsBox.Text.Trim();
        }

        UpdatePreview();
    }

    private void InstancesList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading)
            return;

        _current = InstancesList.SelectedItem as StrategyInstance;
        LoadCurrent();
        UpdatePreview();
    }

    private void LoadCurrent()
    {
        _loading = true;
        try
        {
            var hasInstance = _current is not null;
            ShowEditorEnabled(hasInstance);

            if (_current is null)
                return;

            var isGlobal = _current.IsGlobalSegment;
            InstanceFields.Visibility = isGlobal ? Visibility.Collapsed : Visibility.Visible;
            GlobalSegmentFields.Visibility = isGlobal ? Visibility.Visible : Visibility.Collapsed;

            if (isGlobal)
            {
                GlobalSegmentBox.Text = _current.RawArgs;
            }
            else
            {
                NameBox.Text = _current.Name;
                FiltersBox.Text = _current.Filters;
                ExtraBox.Text = _current.Extra;
                PayloadBox.Text = _current.Payload;
                ActionsBox.Text = _current.Actions;
            }
        }
        finally
        {
            _loading = false;
        }
    }

    private void ShowEditorEnabled(bool enabled)
    {
        InstanceFields.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        GlobalSegmentFields.Visibility = Visibility.Collapsed;
        if (!enabled)
            InstancesList.ToolTip = "В профиле нет инстансов. Добавь инстанс кнопкой «+ ДОБАВИТЬ».";
    }

    private List<string> CurrentGlobalArguments()
        => StrategyParser.Tokenize(GlobalBox.Text);

    private void AddInstance_Click(object sender, RoutedEventArgs e)
    {
        var instance = new StrategyInstance
        {
            Name = "Новый инстанс",
            Filters = "--filter-tcp=443",
            Payload = "--payload=tls_client_hello",
            Actions = "--lua-desync=fake"
        };

        _instances.Add(instance);
        InstancesList.SelectedItem = instance;
        InstancesList.ScrollIntoView(instance);
        UpdatePreview();
    }

    private void RemoveInstance_Click(object sender, RoutedEventArgs e)
    {
        if (InstancesList.SelectedItem is not StrategyInstance instance)
            return;

        var index = InstancesList.SelectedIndex;
        _instances.Remove(instance);
        _current = null;

        if (_instances.Count > 0)
            InstancesList.SelectedIndex = Math.Min(index, _instances.Count - 1);
        else
            LoadCurrent();

        UpdatePreview();
    }

    private void MoveUp_Click(object sender, RoutedEventArgs e) => MoveSelected(-1);

    private void MoveDown_Click(object sender, RoutedEventArgs e) => MoveSelected(1);

    private void MoveSelected(int delta)
    {
        if (InstancesList.SelectedItem is not StrategyInstance instance)
            return;

        var index = _instances.IndexOf(instance);
        var target = index + delta;
        if (target < 0 || target >= _instances.Count)
            return;

        _instances.Move(index, target);
        InstancesList.SelectedItem = instance;
        UpdatePreview();
    }

    private void UpdatePreview()
    {
        var args = StrategyParser.BuildArguments(CurrentGlobalArguments(), _instances);
        PreviewBox.Text = args.Count == 0
            ? "(пусто)"
            : _env.WinwsExecutable + " " + string.Join(" ", args.Select(StrategyParser.QuoteToken));
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        foreach (var instance in _instances.Where(i => !i.IsGlobalSegment))
        {
            if (string.IsNullOrWhiteSpace(instance.Name))
            {
                StatusText.Text = "У инстанса нет имени (--name=). Дай имя или удали инстанс.";
                InstancesList.SelectedItem = instance;
                return;
            }
        }

        var global = CurrentGlobalArguments();
        var validation = StrategyParser.EditToDraft(_env, _profile, global, _instances);
        if (!validation.Success)
        {
            StatusText.Text = validation.Message;
            return;
        }

        var result = StrategyParser.SaveProfile(_env, _profile, global, _instances);
        if (!result.Success)
        {
            StatusText.Text = result.Message;
            MessageBox.Show(result.Message, "ZAPRET//CTRL", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        DialogResult = true;
        Close();
    }
}
