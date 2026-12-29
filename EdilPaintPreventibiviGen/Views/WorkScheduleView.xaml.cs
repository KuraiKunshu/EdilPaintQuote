using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using EdilPaintPreventibiviGen.Models;
using EdilPaintPreventibiviGen.Services;

namespace EdilPaintPreventibiviGen.Views;

public partial class WorkScheduleView : UserControl, IDisposable
{
    private Window HostWindow => Window.GetWindow(this) ?? throw new InvalidOperationException("La sezione non e' collegata a una finestra.");
    public event EventHandler? CloseRequested;
    private void RequestClose() => CloseRequested?.Invoke(this, EventArgs.Empty);

    private readonly CancellationTokenSource _lifetime = AppShutdownManager.CreateLinkedTokenSource();
    private readonly DispatcherTimer _refreshTimer = new() { Interval = TimeSpan.FromSeconds(10) };
    private readonly HashSet<QuoteActionsControl> _documentActions = [];
    private readonly DependencyPropertyDescriptor _documentBusyDescriptor =
        DependencyPropertyDescriptor.FromProperty(QuoteActionsControl.IsBusyProperty, typeof(QuoteActionsControl));
    private readonly DependencyPropertyDescriptor _documentMenuDescriptor =
        DependencyPropertyDescriptor.FromProperty(QuoteActionsControl.IsMenuOpenProperty, typeof(QuoteActionsControl));
    private WorkScheduleSnapshot _snapshot = new();
    private DateTime _weekStart = StartOfWeek(DateTime.Today);
    private bool _refreshing;
    private bool _closed;
    private bool _editorOpen;
    private bool _applyingView;
    private bool _updatingCalendarDate;
    private bool? _compactLayout;
    private string? _cacheError;
    private bool _loaded;
    private bool _embedded;
    public static readonly DependencyProperty InlineActionsVisibilityProperty = DependencyProperty.Register(
        nameof(InlineActionsVisibility), typeof(Visibility), typeof(WorkScheduleView), new PropertyMetadata(Visibility.Visible));
    public Visibility InlineActionsVisibility { get => (Visibility)GetValue(InlineActionsVisibilityProperty); set => SetValue(InlineActionsVisibilityProperty, value); }
    public static readonly DependencyProperty CompactAgendaProperty = DependencyProperty.Register(
        nameof(CompactAgenda), typeof(bool), typeof(WorkScheduleView), new PropertyMetadata(false));
    public bool CompactAgenda { get => (bool)GetValue(CompactAgendaProperty); private set => SetValue(CompactAgendaProperty, value); }

    private string _selectedQuoteNumber = "";
    public bool CanClose => !_editorOpen && !DocumentsBusy;
    public IReadOnlyList<WorkScheduleEntry> Entries => _snapshot.Entries;
    public bool IsCurrent => _snapshot.IsCurrent;
    public bool HasOrder(string number) => _snapshot.Orders.Any(order => order.QuoteNumber == number);
    public event EventHandler<WorkContextEventArgs>? ContextSelected;
    public event EventHandler? SnapshotChanged;
    private bool DocumentsBusy => _documentActions.Any(control => control.IsBusy || control.IsMenuOpen);

    public WorkScheduleView()
    {
        InitializeComponent();
        _refreshTimer.Tick += OnTimerTick;
        Loaded += OnLoaded;
        ((FrameworkElement)Content).SizeChanged += OnContentSizeChanged;
        CalendarBody.SizeChanged += (_, e) =>
        {
            CompactAgenda = e.NewSize.Width < 680;
            // Keep the schedule reachable if filters and connection or conflict notices stack up.
            CalendarExtras.MaxHeight = e.NewSize.Height * 0.4;
        };
        UpdateWeekLabel();
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_loaded) return;
        _loaded = true;
        ApplySnapshot(ReadCachedSnapshot(_weekStart));
        await RefreshAsync();
        if (!_closed) _refreshTimer.Start();
    }

    private async void OnTimerTick(object? sender, EventArgs e)
    {
        if (IsVisible && !_closed) await RefreshAsync();
    }

    public async Task RefreshAsync()
    {
        if (_refreshing || _closed || DocumentsBusy) return;
        if (App.WorkSchedule == null)
        {
            ApplySnapshot(new WorkScheduleSnapshot { From = _weekStart, To = _weekStart.AddDays(7) });
            return;
        }
        _refreshing = true;
        BtnRefresh.IsEnabled = false;
        var requestedWeek = _weekStart;
        try
        {
            var snapshot = await App.WorkSchedule.GetLatestAsync(requestedWeek, requestedWeek.AddDays(7), _lifetime.Token);
            if (!_closed && requestedWeek == _weekStart) { ApplySnapshot(snapshot); SnapshotChanged?.Invoke(this, EventArgs.Empty); }
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!_closed && requestedWeek == _weekStart)
            {
                ApplySnapshot(ReadCachedSnapshot(requestedWeek));
                TxtConnectionNotice.Text = _cacheError ?? $"Aggiornamento non riuscito. {ex.Message}";
                ConnectionNotice.Visibility = Visibility.Visible;
            }
        }
        finally
        {
            _refreshing = false;
            if (!_closed)
            {
                BtnRefresh.IsEnabled = !DocumentsBusy;
                // A week change while a request was in flight needs its own fresh read.
                if (requestedWeek != _weekStart) await RefreshAsync();
            }
        }
    }

    private WorkScheduleSnapshot ReadCachedSnapshot(DateTime weekStart)
    {
        _cacheError = null;
        try
        {
            return App.WorkSchedule?.CachedSnapshot(weekStart, weekStart.AddDays(7)) ??
                new WorkScheduleSnapshot { From = weekStart, To = weekStart.AddDays(7) };
        }
        catch (Exception ex)
        {
            // A database change invalidates the service as well as its old local cache.
            _cacheError = ex.Message;
            return new WorkScheduleSnapshot { From = weekStart, To = weekStart.AddDays(7) };
        }
    }

    private void ApplySnapshot(WorkScheduleSnapshot snapshot)
    {
        // Keep a card attached while its document is being prepared or its actions menu is open.
        if (DocumentsBusy) return;
        _snapshot = snapshot;
        RefreshEmployeeFilter();
        var conflicts = WorkScheduleConflictDetector.Find(snapshot.Entries);
        var conflictsByEntry = conflicts.SelectMany(conflict => new[]
            {
                new KeyValuePair<Guid, string>(conflict.FirstEntryId, conflict.Message),
                new KeyValuePair<Guid, string>(conflict.SecondEntryId, conflict.Message)
            }).GroupBy(pair => pair.Key).ToDictionary(group => group.Key,
                group => string.Join("\n", group.Select(pair => pair.Value).Distinct(StringComparer.Ordinal)));
        ConflictNotice.Visibility = conflictsByEntry.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        TxtConflictNotice.Text = $"{conflictsByEntry.Count} impegni con assegnazioni sovrapposte. " +
            "Apri i riquadri evidenziati e verifica squadra e orari.";
        if (ChkShowInactive.IsChecked != true && snapshot.Entries.Any(entry =>
                conflictsByEntry.ContainsKey(entry.Id) && entry.Kind == WorkScheduleEntryKind.Job && !entry.IsActiveOrder))
            TxtConflictNotice.Text += " Per consultare gli ordini non attivi, abilita il filtro sopra.";
        var search = TxtCalendarSearch.Text;
        var employeeId = (CmbEmployeeFilter.SelectedItem as EmployeeFilterOption)?.Id;
        var filter = (WorkScheduleViewFilterKind)Math.Max(0, CmbActivityFilter.SelectedIndex);
        var visibleEntries = snapshot.Entries.Where(entry => entry.Date.Date >= _weekStart && entry.Date.Date < _weekStart.AddDays(7) &&
            WorkScheduleViewFilter.Matches(entry, search, employeeId, filter, ChkShowInactive.IsChecked == true,
                conflictsByEntry.ContainsKey(entry.Id))).ToList();
        int planned = visibleEntries.Count(entry => entry.Kind == WorkScheduleEntryKind.Job && entry.Status == WorkScheduleEntryStatus.Planned);
        int withoutCrew = visibleEntries.Count(entry => entry.Kind == WorkScheduleEntryKind.Job && entry.Status == WorkScheduleEntryStatus.Planned && entry.EmployeeIds.Count == 0);
        int finished = visibleEntries.Count(entry => entry.Kind == WorkScheduleEntryKind.Job && entry.Status == WorkScheduleEntryStatus.Completed);
        int absences = visibleEntries.Count(entry => entry.Kind == WorkScheduleEntryKind.Absence);
        var summary = new List<string> { $"{planned} {(planned == 1 ? "intervento programmato" : "interventi programmati")}" };
        if (withoutCrew > 0) summary.Add($"{withoutCrew} senza squadra");
        if (finished > 0) summary.Add($"{finished} {(finished == 1 ? "finito" : "finiti")}");
        if (absences > 0) summary.Add($"{absences} {(absences == 1 ? "assenza" : "assenze")}");
        TxtCalendarSummary.Text = string.Join(" · ", summary);
        bool filtered = !string.IsNullOrWhiteSpace(search) || employeeId.HasValue || filter != WorkScheduleViewFilterKind.All || ChkShowInactive.IsChecked == true;
        TxtFilters.Text = filtered ? "Filtri attivi" : "Filtri";
        if (!string.IsNullOrWhiteSpace(search) || employeeId.HasValue || filter != WorkScheduleViewFilterKind.All)
            TxtCalendarSummary.Text = $"Risultati dei filtri: {visibleEntries.Count} attività · " + TxtCalendarSummary.Text;
        var cards = visibleEntries.OrderBy(entry => entry.StartMinutes)
            .ThenBy(entry => entry.Title, StringComparer.CurrentCultureIgnoreCase)
            .Select(entry => new WorkScheduleCard(entry, snapshot.Settings.UseEmployeeAbbreviations, this,
                conflictsByEntry.GetValueOrDefault(entry.Id, string.Empty), snapshot.IsCurrent,
                _selectedQuoteNumber.Length > 0 && entry.QuoteNumber == _selectedQuoteNumber))
            .ToList();
        var days = Enumerable.Range(0, 7).Select(offset =>
        {
            var date = _weekStart.AddDays(offset);
            var entries = cards.Where(card => card.Entry.Date.Date == date).ToList();
            var culture = CultureInfo.GetCultureInfo("it-IT");
            return new WorkScheduleDay
            {
                Date = date,
                WeekDay = culture.TextInfo.ToTitleCase(date.ToString("dddd", culture)),
                DayLabel = date.ToString("dd MMM", culture),
                Entries = entries,
                Groups = BuildGroups(date, entries),
                CountLabel = DayCountLabel(entries),
                Background = (Brush)FindResource(date == DateTime.Today ? "TodayBrush" : "DayPanelBrush"),
                DateBrush = (Brush)FindResource(date == DateTime.Today ? "OrderAccentBrush" : "DefaultTextBrush"),
                CanEdit = snapshot.IsCurrent,
                EmptyVisibility = entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed
            };
        }).ToList();
        ItemsDays.ItemsSource = ItemsAgenda.ItemsSource = days;

        IReadOnlyList<WorkScheduleDayGroup> BuildGroups(DateTime date, List<WorkScheduleCard> entries)
        {
            if (ChkGroupByCrew.IsChecked != true)
                return [new WorkScheduleDayGroup(date, string.Empty, entries)];

            var cardsById = entries.ToDictionary(card => card.Entry.Id);
            var groups = WorkScheduleCrewGrouping.Group(entries.Select(card => card.Entry))
                .Select(group =>
                {
                    var first = group.First();
                    var crew = first.EmployeeIds.ToArray();
                    string title = crew.Length == 0 ? "Squadra da assegnare" : $"Squadra · {cardsById[first.Id].Crew}";
                    return new WorkScheduleDayGroup(date, title, group.Select(entry => cardsById[entry.Id]).ToList(), crew, snapshot.IsCurrent);
                })
                .OrderBy(group => group.CrewIds?.Count == 0)
                .ThenBy(group => group.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
            var absencesInDay = entries.Where(card => card.Entry.Kind == WorkScheduleEntryKind.Absence).ToList();
            if (absencesInDay.Count > 0)
                groups.Add(new WorkScheduleDayGroup(date, "Assenze e indisponibilità", absencesInDay));
            return groups;
        }

        RefreshOrders();
        BtnAbsence.IsEnabled = snapshot.IsCurrent;
        ConnectionNotice.Visibility = snapshot.IsCurrent ? Visibility.Collapsed : Visibility.Visible;
        TxtConnectionNotice.Text = snapshot.HasCachedData
            ? "Connessione non disponibile: consulta l’ultima copia scaricata. Per cambiare squadre e orari serve il database."
            : "Questa settimana non è disponibile nella copia locale. Connettiti al database per caricare il calendario.";
        if (!snapshot.IsCurrent && _cacheError != null) TxtConnectionNotice.Text = _cacheError;
        TxtSyncStatus.Text = snapshot.UpdatedAtUtc is { } timestamp
            ? $"{(snapshot.IsCurrent ? "Database aggiornato" : "Copia locale")} · {timestamp.ToLocalTime():dd/MM HH:mm:ss}"
            : "In attesa del database";
    }

    private static string DayCountLabel(List<WorkScheduleCard> entries)
    {
        if (entries.Count == 0) return "Nessuna attività";
        int jobs = entries.Count(card => card.Entry.Kind == WorkScheduleEntryKind.Job);
        int absences = entries.Count - jobs;
        var parts = new List<string>();
        if (jobs > 0) parts.Add($"{jobs} {(jobs == 1 ? "intervento" : "interventi")}");
        if (absences > 0) parts.Add($"{absences} {(absences == 1 ? "assenza" : "assenze")}");
        return string.Join(" · ", parts);
    }

    private void RefreshEmployeeFilter()
    {
        var selectedId = (CmbEmployeeFilter.SelectedItem as EmployeeFilterOption)?.Id;
        var directory = _snapshot.Employees.Concat(_snapshot.Entries.SelectMany(entry => entry.Employees))
            .GroupBy(employee => employee.Id).Select(group => group.First());
        var options = directory.Select(employee => new EmployeeFilterOption(employee.Id,
                string.Join(" · ", new[] { $"{employee.FirstName} {employee.LastName}".Trim(), employee.Abbreviation }
                    .Where(part => !string.IsNullOrWhiteSpace(part)))))
            .OrderBy(option => option.Label, StringComparer.CurrentCultureIgnoreCase).ToList();
        // An employee removed from the directory must not silently reset an active filter.
        if (selectedId.HasValue && options.All(option => option.Id != selectedId) && CmbEmployeeFilter.SelectedItem is EmployeeFilterOption old)
            options.Add(old);
        options.Insert(0, new EmployeeFilterOption(null, "Tutti i dipendenti"));
        _applyingView = true;
        try
        {
            CmbEmployeeFilter.ItemsSource = options;
            CmbEmployeeFilter.SelectedItem = options.FirstOrDefault(option => option.Id == selectedId) ?? options[0];
        }
        finally { _applyingView = false; }
    }

    private void RefreshOrders()
    {
        if (ItemsOrders == null || TxtOrderSearch == null || ChkUnplannedOnly == null || DocumentsBusy) return;
        var selectedNumber = (ItemsOrders.SelectedItem as WorkScheduleOrder)?.QuoteNumber;
        var terms = TxtOrderSearch.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var comparer = CultureInfo.GetCultureInfo("it-IT").CompareInfo;
        var orders = _snapshot.Orders.Where(order =>
                (ChkUnplannedOnly.IsChecked != true || order.PlannedInterventions == 0) &&
                terms.All(term => comparer.IndexOf($"{order.CustomerName} {order.SiteName} {order.ReferenceName} {order.QuoteNumber}", term,
                    CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0))
            .OrderBy(order => order.Title, StringComparer.CurrentCultureIgnoreCase).ThenBy(order => order.QuoteNumber).ToList();
        ItemsOrders.ItemsSource = orders;
        ItemsOrders.SelectedItem = orders.FirstOrDefault(order => order.QuoteNumber == selectedNumber);
        TxtOrderCount.Text = $"{orders.Count} di {_snapshot.Orders.Count} ordini";
        TxtNoOrders.Visibility = orders.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        TxtNoOrders.Text = _snapshot.Orders.Count == 0 ? "Nessun ordine attivo disponibile." : "Nessun risultato per questi filtri.";
        UpdateNewButton();
    }

    private void UpdateNewButton()
    {
        BtnNewIntervention.IsEnabled = !DocumentsBusy && _snapshot.IsCurrent && ItemsOrders.SelectedItem is WorkScheduleOrder;
        if (BtnQuickNew != null) BtnQuickNew.IsEnabled = !DocumentsBusy && _snapshot.IsCurrent && _snapshot.Orders.Count > 0;
    }
    private void OnOrderFilterChanged(object sender, RoutedEventArgs e) => RefreshOrders();
    private void OnCalendarViewChanged(object sender, RoutedEventArgs e)
    {
        if (AgendaScroll == null || WeekScroll == null || DocumentsBusy) return;
        bool agenda = BtnAgendaView.IsChecked == true;
        AgendaScroll.Visibility = agenda ? Visibility.Visible : Visibility.Collapsed;
        WeekScroll.Visibility = agenda ? Visibility.Collapsed : Visibility.Visible;
        ChkGroupByCrew.Visibility = agenda ? Visibility.Collapsed : Visibility.Visible;
    }
    private void OnCalendarFilterChanged(object sender, RoutedEventArgs e)
    {
        if (!_applyingView && ItemsAgenda != null && ItemsDays != null && TxtCalendarSearch != null && CmbEmployeeFilter != null && CmbActivityFilter != null && ChkShowInactive != null)
            ApplySnapshot(_snapshot);
    }
    private void OnClearCalendarFiltersClick(object sender, RoutedEventArgs e)
    {
        if (DocumentsBusy) return;
        _applyingView = true;
        try
        {
            TxtCalendarSearch.Clear();
            CmbEmployeeFilter.SelectedIndex = 0;
            CmbActivityFilter.SelectedIndex = 0;
            ChkShowInactive.IsChecked = false;
        }
        finally { _applyingView = false; }
        ApplySnapshot(_snapshot);
    }
    private async void OnCalendarDateChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingCalendarDate || DocumentsBusy || CalendarDate.SelectedDate is not { } date) return;
        var week = StartOfWeek(date);
        if (week != _weekStart) await NavigateAsync(week);
    }
    private void OnCalendarDateValidationError(object sender, DatePickerDateValidationErrorEventArgs e)
    {
        e.ThrowException = false;
        CalendarDate.ToolTip = "Data non valida. Inserisci una data nel formato gg/mm/aaaa.";
    }
    private void OnToggleOrdersClick(object sender, RoutedEventArgs e) => SetOrdersVisible(OrdersPanel.Visibility != Visibility.Visible);
    private void SetOrdersVisible(bool visible)
    {
        if (_embedded) visible = false;
        if (DocumentsBusy) return;
        OrdersPanel.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        OrdersColumn.Width = new GridLength(visible ? 300 : 0);
        OrdersGap.Width = new GridLength(visible ? 16 : 0);
        BtnToggleOrders.Content = visible ? "Nascondi ordini" : "Mostra ordini";
    }
    private void OnContentSizeChanged(object sender, SizeChangedEventArgs e) => ApplyResponsiveLayout();
    private void ApplyResponsiveLayout()
    {
        var body = (FrameworkElement)Content;
        bool wrapActions = body.ActualWidth < (_embedded ? 720 : 960);
        Grid.SetColumn(CalendarActions, wrapActions ? 0 : 1);
        Grid.SetRow(CalendarActions, wrapActions ? 1 : 0);
        bool compact = body.ActualWidth < 1100 || body.ActualHeight < 700;
        if (_compactLayout == compact || DocumentsBusy) return;
        _compactLayout = compact;
        SetOrdersVisible(!compact);
    }
    private void OnOrderSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateNewButton();
        if (!_embedded && ItemsOrders.SelectedItem is WorkScheduleOrder order)
            ContextSelected?.Invoke(this, new(order.QuoteNumber, order.Title));
    }
    public void ConfigureEmbedded()
    {
        _embedded = true;
        CalendarHeader.Visibility = Visibility.Collapsed;
        BtnToggleOrders.Visibility = Visibility.Collapsed;
        TxtCalendarHelp.Text = "Clic per selezionare · Doppio clic per modificare · Azioni disponibili anche nella barra del cantiere.";
        UseSharedCommands(true);
        SetOrdersVisible(false);
    }
    public void UseSharedCommands(bool shared)
    {
        BtnRefresh.Visibility = shared ? Visibility.Collapsed : Visibility.Visible;
        InlineActionsVisibility = shared ? Visibility.Collapsed : Visibility.Visible;
        TxtCalendarHelp.Visibility = shared ? Visibility.Collapsed : Visibility.Visible;
    }
    public void SelectQuote(string number)
    {
        if (_selectedQuoteNumber == number) return;
        _selectedQuoteNumber = number;
        ItemsOrders.SelectedItem = _snapshot.Orders.FirstOrDefault(order => order.QuoteNumber == number);
        if (ItemsAgenda.ItemsSource is IEnumerable<WorkScheduleDay> days)
            foreach (var card in days.SelectMany(day => day.Entries)) card.SetSelected(number.Length > 0 && card.Entry.QuoteNumber == number);
    }
    public Task EditEntryAsync(WorkScheduleEntry entry) => OpenEditorAsync(entry: entry);
    public Task PlanSelectedAsync(string number)
    {
        ItemsOrders.SelectedItem = _snapshot.Orders.FirstOrDefault(order => order.QuoteNumber == number);
        if (ItemsOrders.SelectedItem == null) throw new InvalidOperationException("Questo lavoro non è più fra gli ordini attivi. Aggiorna l’elenco prima di programmarlo.");
        return OpenEditorAsync();
    }
    private async void OnRefreshClick(object sender, RoutedEventArgs e) => await RefreshAsync();
    private async void OnPreviousWeekClick(object sender, RoutedEventArgs e) => await NavigateAsync(_weekStart.AddDays(-7));
    private async void OnNextWeekClick(object sender, RoutedEventArgs e) => await NavigateAsync(_weekStart.AddDays(7));
    private async void OnTodayClick(object sender, RoutedEventArgs e) => await NavigateAsync(StartOfWeek(DateTime.Today));

    private async Task NavigateAsync(DateTime weekStart)
    {
        if (DocumentsBusy) return;
        _weekStart = weekStart;
        UpdateWeekLabel();
        ApplySnapshot(ReadCachedSnapshot(_weekStart));
        await RefreshAsync();
    }

    private void UpdateWeekLabel()
    {
        var end = _weekStart.AddDays(6);
        var culture = CultureInfo.GetCultureInfo("it-IT");
        string start = _weekStart.ToString(_weekStart.Month == end.Month ? "%d" : "d MMM", culture);
        TxtWeek.Text = $"{start} – {end.ToString("d MMM yyyy", culture)}";
        _updatingCalendarDate = true;
        try { CalendarDate.SelectedDate = _weekStart; }
        finally { _updatingCalendarDate = false; }
        CalendarDate.ToolTip = "Scegli una data per aprire la sua settimana";
    }
    private static DateTime StartOfWeek(DateTime date) => date.Date.AddDays(-((7 + (int)date.DayOfWeek - (int)DayOfWeek.Monday) % 7));

    internal static string OrderWarningText(WorkScheduleEntry entry) => entry.IsOrderDeleted
        ? "Ordine eliminato: verifica intervento."
        : entry.OrderStatus switch
        {
            QuoteStatus.Finito => "Ordine finito: verifica intervento.",
            QuoteStatus.Rifiutato => "Ordine rifiutato: verifica intervento.",
            _ => "Ordine non più nell’elenco Ordini: verifica intervento."
        };

    private async void OnNewInterventionClick(object sender, RoutedEventArgs e) => await OpenEditorAsync();
    private async void OnOrderDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (IsDocumentActionSource(e.OriginalSource as DependencyObject)) return;
        if (_snapshot.IsCurrent && ItemsOrders.SelectedItem is WorkScheduleOrder) await OpenEditorAsync();
    }

    private static bool IsDocumentActionSource(DependencyObject? source)
    {
        while (source != null)
        {
            if (source is QuoteActionsControl) return true;
            source = source is Visual ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source);
        }
        return false;
    }
    private async void OnAbsenceClick(object sender, RoutedEventArgs e) => await OpenEditorAsync(absence: true);
    private async void OnAddForDayClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: WorkScheduleDay day }) await OpenEditorAsync(date: day.Date);
        else if (sender is Button { Tag: WorkScheduleDayGroup group }) await OpenEditorAsync(date: group.Date, crew: group.CrewIds);
    }
    private async void OnEntryClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: WorkScheduleEntry entry }) return;
        ContextSelected?.Invoke(this, new(entry.QuoteNumber, entry.Title, entry));
        if (!_embedded) await OpenEditorAsync(entry: entry);
    }
    private async void OnEntryDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_embedded && sender is Button { Tag: WorkScheduleEntry entry }) { e.Handled = true; await OpenEditorAsync(entry: entry); }
    }

    private async Task OpenEditorAsync(WorkScheduleEntry? entry = null, bool absence = false, DateTime? date = null,
        IReadOnlyList<Guid>? crew = null)
    {
        if (_editorOpen || DocumentsBusy || _closed || AppShutdownManager.IsShutdownRequested || (entry == null && !_snapshot.IsCurrent)) return;
        var order = crew == null ? ItemsOrders.SelectedItem as WorkScheduleOrder : null;
        if (entry == null && !absence && order == null && _snapshot.Orders.Count == 0)
        {
            MessageBox.Show(HostWindow, "Non ci sono ordini attivi da programmare. Il calendario usa i lavori presenti nell’elenco Ordini.",
                "Programmazione lavori", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        _editorOpen = true;
        try
        {
            var initialDate = date ?? (DateTime.Today >= _weekStart && DateTime.Today < _weekStart.AddDays(7) ? DateTime.Today : _weekStart);
            var initialSlot = WorkScheduleSlotKind.FullDay;
            var snapshot = _snapshot;
            while (!_closed && !DocumentsBusy && !AppShutdownManager.IsShutdownRequested)
            {
                var editor = new WorkScheduleEditorWindow(snapshot, order, entry, absence, initialDate, crew, initialSlot) { Owner = HostWindow };
                editor.ShowDialog();
                if (editor.FollowUpFrom is not { } previous)
                {
                    if (editor.HasChangesSaved) await RefreshAsync();
                    break;
                }

                bool useAfternoon = previous.SlotKind == WorkScheduleSlotKind.Morning;
                initialDate = useAfternoon || previous.Date == DateTime.MaxValue.Date ? previous.Date : previous.Date.AddDays(1);
                initialSlot = useAfternoon ? WorkScheduleSlotKind.Afternoon : WorkScheduleSlotKind.FullDay;
                var week = StartOfWeek(initialDate);
                var service = App.WorkSchedule;
                var updated = service == null ? null : await service.GetLatestAsync(week, week.AddDays(7), _lifetime.Token);
                if (_closed || AppShutdownManager.IsShutdownRequested) break;
                if (updated is not { IsCurrent: true } || updated.Orders.Count == 0)
                {
                    await RefreshAsync();
                    if (!_closed)
                        MessageBox.Show(HostWindow, "L’intervento è stato salvato. Per aggiungerne un altro serve un elenco aggiornato di ordini attivi.",
                            "Programmazione lavori", MessageBoxButton.OK, MessageBoxImage.Information);
                    break;
                }

                _weekStart = week;
                UpdateWeekLabel();
                ApplySnapshot(updated);
                SnapshotChanged?.Invoke(this, EventArgs.Empty);
                snapshot = updated;
                crew = previous.EmployeeIds;
                order = null;
                entry = null;
            }
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!_closed)
                MessageBox.Show(HostWindow, ex.Message, "Programmazione lavori", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { _editorOpen = false; }
    }

    private void OnQuoteActionsLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is QuoteActionsControl control && _documentActions.Add(control))
        {
            _documentBusyDescriptor.AddValueChanged(control, OnDocumentBusyChanged);
            _documentMenuDescriptor.AddValueChanged(control, OnDocumentBusyChanged);
        }
    }

    private void OnQuoteActionsUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is QuoteActionsControl control && _documentActions.Remove(control))
        {
            _documentBusyDescriptor.RemoveValueChanged(control, OnDocumentBusyChanged);
            _documentMenuDescriptor.RemoveValueChanged(control, OnDocumentBusyChanged);
        }
    }

    private void OnDocumentBusyChanged(object? sender, EventArgs e)
    {
        if (_closed) return;
        bool busy = DocumentsBusy;
        bool preparingDocument = _documentActions.Any(control => control.IsBusy);
        // Keeping the target enabled lets the open context menu continue receiving its click.
        ItemsDays.IsEnabled = !preparingDocument;
        ItemsAgenda.IsEnabled = !preparingDocument;
        ItemsOrders.IsEnabled = !preparingDocument;
        BtnPreviousWeek.IsEnabled = !busy;
        BtnToday.IsEnabled = !busy;
        BtnNextWeek.IsEnabled = !busy;
        CalendarDate.IsEnabled = !busy;
        BtnToggleOrders.IsEnabled = !busy;
        BtnAbsence.IsEnabled = !busy && _snapshot.IsCurrent;
        BtnRefresh.IsEnabled = !busy && !_refreshing;
        TxtOrderSearch.IsEnabled = !busy;
        ChkUnplannedOnly.IsEnabled = !busy;
        ChkShowInactive.IsEnabled = !busy;
        TxtCalendarSearch.IsEnabled = !busy;
        CmbEmployeeFilter.IsEnabled = !busy;
        CmbActivityFilter.IsEnabled = !busy;
        BtnClearFilters.IsEnabled = !busy;
        BtnFilters.IsEnabled = !busy;
        BtnAgendaView.IsEnabled = BtnWeekView.IsEnabled = !busy;
        ChkGroupByCrew.IsEnabled = !busy;
        UpdateNewButton();
        if (!busy)
        {
            ApplyResponsiveLayout();
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(async () =>
            {
                // Menu closure can precede MenuItem.Click: let that action mark itself busy first.
                if (!_closed && !DocumentsBusy) await RefreshAsync();
            }));
        }
    }
    public void Dispose()
    {
        if (_closed) return;
        _closed = true;
        _refreshTimer.Stop();
        _refreshTimer.Tick -= OnTimerTick;
        foreach (var control in _documentActions)
        {
            _documentBusyDescriptor.RemoveValueChanged(control, OnDocumentBusyChanged);
            _documentMenuDescriptor.RemoveValueChanged(control, OnDocumentBusyChanged);
        }
        _documentActions.Clear();
        _lifetime.Cancel();
        _lifetime.Dispose();
    }
    private void OnCloseClick(object sender, RoutedEventArgs e) => RequestClose();
    private void OnHeaderMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left) HostWindow.DragMove();
    }

    private sealed class WorkScheduleDay
    {
        public DateTime Date { get; init; }
        public string WeekDay { get; init; } = string.Empty;
        public string DayLabel { get; init; } = string.Empty;
        public string CountLabel { get; init; } = string.Empty;
        public List<WorkScheduleCard> Entries { get; init; } = [];
        public IReadOnlyList<WorkScheduleDayGroup> Groups { get; init; } = [];
        public Brush Background { get; init; } = Brushes.White;
        public Brush DateBrush { get; init; } = Brushes.Black;
        public bool CanEdit { get; init; }
        public Visibility EmptyVisibility { get; init; }
    }

    private sealed record WorkScheduleDayGroup(DateTime Date, string Title, IReadOnlyList<WorkScheduleCard> Entries,
        IReadOnlyList<Guid>? CrewIds = null, bool CanEdit = false)
    {
        public Visibility TitleVisibility => Title.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        public Visibility AddVisibility => CrewIds != null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility CardCrewVisibility => CrewIds == null ? Visibility.Visible : Visibility.Collapsed;
    }

    private sealed record EmployeeFilterOption(Guid? Id, string Label);

    private sealed class WorkScheduleCard : INotifyPropertyChanged
    {
        public bool IsSelected { get; private set; }
        public event PropertyChangedEventHandler? PropertyChanged;
        public void SetSelected(bool selected)
        {
            if (IsSelected == selected) return;
            IsSelected = selected;
            PropertyChanged?.Invoke(this, new(nameof(IsSelected)));
        }
        public WorkScheduleEntry Entry { get; }
        public string Heading { get; }
        public string Subtitle { get; }
        public Brush StatusBrush { get; }
        public string Crew { get; }
        public string Status { get; }
        public string NotesPreview => Entry.Notes;
        public Visibility NotesVisibility => string.IsNullOrWhiteSpace(Entry.Notes) ? Visibility.Collapsed : Visibility.Visible;
        public string ConflictText { get; }
        public Visibility ConflictVisibility => string.IsNullOrWhiteSpace(ConflictText) ? Visibility.Collapsed : Visibility.Visible;
        public string MaterialWarning { get; }
        public Visibility MaterialWarningVisibility => Entry.HasMaterialWarning ? Visibility.Visible : Visibility.Collapsed;
        public string OrderWarning => OrderWarningText(Entry);
        public Visibility OrderWarningVisibility => Entry.HasOrderWarning ? Visibility.Visible : Visibility.Collapsed;
        public Visibility DocumentActionsVisibility => Entry.Kind == WorkScheduleEntryKind.Job ? Visibility.Visible : Visibility.Collapsed;
        public bool CanComplete { get; }
        public WorkScheduleCard(WorkScheduleEntry entry, bool abbreviations, FrameworkElement resources, string conflictText = "", bool canComplete = true, bool selected = false)
        {
            CanComplete = canComplete;
            Entry = entry;
            ConflictText = conflictText;
            IsSelected = selected;
            bool absence = entry.Kind == WorkScheduleEntryKind.Absence;
            bool finished = entry.Status == WorkScheduleEntryStatus.Completed;
            Heading = absence ? entry.AbsenceReason : string.IsNullOrWhiteSpace(entry.CustomerName) ? "Cliente non indicato" : entry.CustomerName;
            Subtitle = absence ? "" : $"Ordine {entry.QuoteNumber}";
            Crew = entry.Employees.Count == 0 ? "Squadra da assegnare" : string.Join(" · ", entry.Employees.Select(employee =>
                abbreviations && !string.IsNullOrWhiteSpace(employee.Abbreviation) ? employee.Abbreviation :
                    $"{employee.FirstName} {employee.LastName}".Trim()));
            Status = absence ? "Assenza" : finished ? "Finito" : "Programmato";
            StatusBrush = (Brush)resources.FindResource(absence ? "AbsenceBrush" : finished ? "FinishedBrush" :
                entry.EmployeeIds.Count == 0 ? "UnstaffedBrush" : "PlannedBrush");
            MaterialWarning = entry.ExpectedDeliveryDate?.Date > entry.Date.Date
                ? $"Materiali previsti il {entry.ExpectedDeliveryDate:dd/MM}" : $"Materiali: {entry.MaterialStatus}";
        }
    }
}
