using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace KR.Rebar.Revit2024.Team
{
    internal partial class TeamWindow : Window
    {
        private readonly Activity activity;
        private readonly bool canSync;
        private readonly DispatcherTimer timer;
        private CancellationTokenSource cancellation;
        private TeamRoom room;
        private bool busy, connected, stopped;
        private string presence = "Проект открыт", previousMessages, previousMembers;
        private DateTime nextPoll, nextPresence;
        internal readonly string Identity;
        internal event Action Synchronize;

        internal TeamWindow(string project, string identity, string alias, bool workshared, Activity stats)
        {
            InitializeComponent();
            Project.Text = project;
            Project.ToolTip = project;
            Identity = identity;
            activity = stats;
            canSync = workshared && identity != null;
            Sync.IsEnabled = canSync;
            if (!canSync) Sync.ToolTip = "Нужен сохранённый совместный проект с доступным хранилищем.";
            Alias.Text = alias ?? "";
            if (identity == null)
            {
                ConsentLabel.Text = "Сохраните проект и заново откройте «Команду», чтобы подключить чат.";
                Join.IsEnabled = Browse.IsEnabled = Alias.IsEnabled = RoomPath.IsEnabled = false;
            }
            else PathLabel.Text = "Общая папка  ·  проект " + TeamRoom.ProjectKey(identity).Substring(0, 8);
            RoomTab.Checked += ChangePage;
            StatsTab.Checked += ChangePage;
            LogTab.Checked += ChangePage;
            timer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher);
            timer.Interval = TimeSpan.FromSeconds(2);
            timer.Tick += Tick;
            Loaded += delegate
            {
                if (!Available) return;
                Dispatcher.ShutdownStarted -= OnShutdown;
                Dispatcher.ShutdownStarted += OnShutdown;
                timer.Start();
            };
        }

        private bool Available { get { return !stopped && !Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished; } }

        private void OnShutdown(object sender, EventArgs args) { StopExchange(); }

        protected override void OnClosed(EventArgs e)
        {
            try { StopExchange(); }
            finally { base.OnClosed(e); }
        }

        internal void ShowPage(bool log)
        {
            if (!Available) return;
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            if (log) LogTab.IsChecked = true;
            else RoomTab.IsChecked = true;
            Activate();
        }

        private void ChangePage(object sender, RoutedEventArgs args)
        {
            RoomPanel.Visibility = RoomTab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            StatsPanel.Visibility = StatsTab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            LogPanel.Visibility = LogTab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            if (StatsTab.IsChecked == true) ShowStats();
            if (LogTab.IsChecked == true) RefreshLog(this, args);
            if (RoomTab.IsChecked == true) RoomTab.Content = "Команда";
        }

        internal void UpdatePresence(string category) { presence = category; }

        internal void StopExchange()
        {
            if (stopped) return;
            stopped = true;
            try
            {
                Dispatcher.ShutdownStarted -= OnShutdown;
                timer.Stop();
                timer.Tick -= Tick;
            }
            finally { Disconnect(); }
        }

        private void Finish(object sender, RoutedEventArgs args) { Close(); }

        internal void Note(string text, bool warn)
        {
            if (!Available) return;
            Status.Text = text;
            Status.Foreground = (Brush)FindResource(warn ? "Caution" : "Muted");
        }

        private void SelectFolder(object sender, RoutedEventArgs args)
        {
            try
            {
                using (var dialog = new System.Windows.Forms.FolderBrowserDialog())
                {
                    dialog.Description = "Укажите общую папку проекта с доступом только для участников";
                    dialog.ShowNewFolderButton = false;
                    if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK && Available)
                        RoomPath.Text = dialog.SelectedPath;
                }
            }
            catch (Exception ex) { Note(ex.Message, true); }
        }

        private void JoinClick(object sender, RoutedEventArgs args)
        {
            if (room != null) { Disconnect(); return; }
            if (Identity == null || !Available) return;
            try
            {
                var target = new TeamRoom(RoomPath.Text, Identity, Alias.Text);
                var warning = "Проект «" + Project.Text + "»\n" + RoomPath.Text.Trim() +
                    "\n\nУчастники с доступом к папке увидят ваше имя «" + Alias.Text.Trim() +
                    "», тип активного вида, время подключения и отправленные сообщения. " +
                    "Записи останутся в папке после отключения. Файлы чата доступны всем, у кого есть права на папку. " +
                    "Используйте доверенную папку группы.\n\nПодключиться до закрытия окна?";
                if (MessageBox.Show(this, warning, "Обмен в общей папке", MessageBoxButton.YesNo,
                    MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes || !Available) return;
                cancellation = new CancellationTokenSource();
                room = target;
                RoomPath.IsEnabled = Alias.IsEnabled = Browse.IsEnabled = false;
                Join.Content = "Отключить";
                Connection.Text = "Подключение…";
                Note("Проверяем общую папку. Можно продолжать работу в Revit.", false);
                Exchange(null, null);
            }
            catch (Exception ex)
            {
                Disconnect();
                Note(ex.Message, true);
            }
        }

        private void Disconnect()
        {
            if (cancellation != null)
            {
                cancellation.Cancel();
                cancellation.Dispose();
                cancellation = null;
            }
            room = null;
            connected = busy = false;
            previousMembers = previousMessages = null;
            if (stopped) return;
            Join.Content = "Подключить";
            RoomPath.IsEnabled = Alias.IsEnabled = Browse.IsEnabled = Identity != null;
            Participants.Text = "Участники";
            MemberList.Children.Clear();
            Conversation.Children.Clear();
            EmptyRoom.Visibility = Visibility.Visible;
            EmptyRoom.Text = "Укажите общую папку и подключитесь к чату.";
            Connection.Text = "Только локально";
            RoomTab.Content = "Команда";
            Message.Clear();
            UpdateActions();
            Note("Обмен отключён. Состояние в списке команды исчезнет в течение 75 секунд.", false);
        }

        private void UpdateActions()
        {
            if (!Available) return;
            Message.IsEnabled = connected;
            Ask.IsEnabled = canSync && connected && !busy;
            Send.IsEnabled = connected && !busy && !string.IsNullOrWhiteSpace(Message.Text);
        }

        private void Compose(object sender, TextChangedEventArgs args)
        {
            if (IsInitialized) UpdateActions();
        }

        private void SendKey(object sender, KeyEventArgs args)
        {
            if (args.Key != Key.Enter) return;
            args.Handled = true;
            if (Send.IsEnabled) Exchange(EntryKind.Message, Message.Text);
            else if (busy) Note("Идёт обмен. После завершения нажмите Enter ещё раз.", false);
        }

        private void SendClick(object sender, RoutedEventArgs args) { Exchange(EntryKind.Message, Message.Text); }

        private void AskClick(object sender, RoutedEventArgs args)
        {
            if (!connected || !canSync || busy) return;
            if (MessageBox.Show(this, "Всем участникам чата будет отправлена просьба синхронизировать проект «" +
                Project.Text + "». Каждый участник подтверждает синхронизацию самостоятельно.",
                "Отправить запрос?", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No)
                == MessageBoxResult.Yes)
                Exchange(EntryKind.Sync, "Пожалуйста, синхронизируйте проект.");
        }

        private void SyncClick(object sender, RoutedEventArgs args)
        {
            var request = Synchronize;
            if (canSync && request != null) request();
        }

        private void Tick(object sender, EventArgs args)
        {
            if (!Available) return;
            try
            {
                if (StatsTab.IsChecked == true) ShowStats();
                if (connected && !busy && DateTime.UtcNow >= nextPoll) Exchange(null, null);
            }
            catch (Exception ex) { Note(ex.Message, true); }
        }

        private void Exchange(EntryKind? kind, string text)
        {
            if (busy || room == null || !Available) return;
            busy = true;
            UpdateActions();
            var channel = room;
            var token = cancellation.Token;
            bool join = !connected;
            var status = presence;
            bool pulse = join || DateTime.UtcNow >= nextPresence;
            // Only detached data enters this worker. In particular no document,
            // Revit view, UIApplication or WPF control is read on a pool thread.
            var dispatcher = Dispatcher;
            Task.Run(delegate
            {
                bool sent = false;
                TeamSnapshot snapshot = null;
                Exception error = null;
                try
                {
                    if (join) channel.Connect(token);
                    if (pulse) channel.Publish(EntryKind.Presence, status, DateTime.UtcNow, token);
                    if (kind.HasValue)
                    {
                        channel.Publish(kind.Value, text, DateTime.UtcNow, token);
                        sent = true;
                    }
                    snapshot = channel.ReadSnapshot(DateTime.UtcNow, token);
                }
                catch (OperationCanceledException) { return; }
                catch (Exception ex) { error = ex; }
                if (token.IsCancellationRequested || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished) return;
                try
                {
                    dispatcher.BeginInvoke(new Action(delegate
                    {
                        if (room != channel || !Available || token.IsCancellationRequested) return;
                        try
                        {
                            busy = false;
                            if (sent && kind == EntryKind.Message && Message.Text == text) Message.Clear();
                            if (error != null)
                            {
                                if (join) Disconnect();
                                else
                                {
                                    Connection.Text = "Нет связи";
                                    nextPoll = DateTime.UtcNow.AddSeconds(15);
                                }
                                Log.Error("team-exchange", error);
                                Note((sent ? "Сообщение записано. " : "") + "Проверьте доступ к папке. " +
                                    error.Message, true);
                                return;
                            }
                            bool recovered = Connection.Text == "Нет связи";
                            connected = true;
                            Connection.Text = "Общая папка подключена";
                            nextPoll = DateTime.UtcNow.AddSeconds(8);
                            if (pulse) nextPresence = DateTime.UtcNow.AddSeconds(24);
                            Render(snapshot);
                            if (snapshot.Truncated) Note("Слишком много записей в общей папке. Список неполный.", true);
                            else if (sent) Note(kind == EntryKind.Message ? "Сообщение отправлено." : "Просьба отправлена в чат.", false);
                            else if (join || recovered) Note("Обмен включён до закрытия окна команды.", false);
                        }
                        catch (Exception ex) { Log.Error("team-view", ex); Note(ex.Message, true); }
                        finally { UpdateActions(); }
                    }));
                }
                catch (InvalidOperationException) { /* Dispatcher is shutting down. */ }
            });
        }

        private TextBlock Label(string text, string color, bool bold)
        {
            return new TextBlock
            {
                Text = text, Foreground = (Brush)FindResource(color),
                FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
                TextWrapping = TextWrapping.Wrap, FontSize = bold ? 13 : 12
            };
        }

        private void Render(TeamSnapshot model)
        {
            string members = string.Join("\n", model.Members.Select(x => x.Sender + "\t" + x.Body));
            if (previousMembers != members)
            {
                previousMembers = members;
                Participants.Text = "Участники · " + model.Members.Length;
                MemberList.Children.Clear();
                foreach (var member in model.Members)
                {
                    var name = Label(member.Sender, "Ink", true);
                    name.Margin = new Thickness(0, 8, 0, 1);
                    MemberList.Children.Add(name);
                    MemberList.Children.Add(Label(member.Body, "Muted", false));
                }
            }

            var ids = string.Join("|", model.Messages.Select(x => x.Key));
            if (ids == previousMessages) return;
            if (previousMessages != null && RoomTab.IsChecked != true) RoomTab.Content = "Команда •";
            bool atBottom = previousMessages == null || ChatScroll.VerticalOffset >= ChatScroll.ScrollableHeight - 20;
            previousMessages = ids;
            Conversation.Children.Clear();
            EmptyRoom.Visibility = model.Messages.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            EmptyRoom.Text = "В чате пока нет сообщений.";
            foreach (var entry in model.Messages)
            {
                bool sync = entry.Kind == EntryKind.Sync;
                var meta = Label(entry.Sender + "   ·   " + entry.Utc.ToLocalTime().ToString("dd.MM HH:mm") +
                    (sync ? "   ·   Запрос синхронизации" : ""), sync ? "Caution" : "Primary", true);
                meta.Margin = new Thickness(0, 6, 12, 2);
                var body = Label(entry.Body, "Ink", false);
                body.FontSize = 13;
                body.Margin = new Thickness(0, 0, 12, 8);
                Conversation.Children.Add(meta);
                Conversation.Children.Add(body);
            }
            if (atBottom) ChatScroll.ScrollToEnd();
        }

        private void ShowStats()
        {
            var total = activity.Milliseconds;
            ActiveTime.Text = Activity.Duration(total);
            Edits.Text = activity.Changes.ToString("N0");
            SyncCount.Text = activity.Syncs.ToString("N0");
            Activities.Children.Clear();
            if (total == 0)
                Activities.Children.Add(Label("Переключитесь в проект Revit, чтобы накопить время.", "Muted", false));
            foreach (var stat in activity.Breakdown)
            {
                var row = new DockPanel { Margin = new Thickness(0, 5, 0, 5) };
                var name = Label(stat.Key, "Ink", false);
                name.Width = 155;
                var elapsed = Label(Activity.Duration(stat.Value), "Ink", true);
                elapsed.Width = 92;
                elapsed.TextAlignment = TextAlignment.Right;
                DockPanel.SetDock(elapsed, Dock.Right);
                row.Children.Add(elapsed);
                row.Children.Add(name);
                row.Children.Add(new ProgressBar
                {
                    Maximum = total, Value = stat.Value, Height = 6, BorderThickness = new Thickness(0),
                    VerticalAlignment = VerticalAlignment.Center, Background = (Brush)FindResource("BlueWash"),
                    Foreground = (Brush)FindResource("Accent")
                });
                Activities.Children.Add(row);
            }
        }

        private static string LocalRoot
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KR.Rebar"); }
        }

        private static string InstallDirectory
        {
            get { return Path.GetDirectoryName(typeof(TeamWindow).Assembly.Location); }
        }

        private void RefreshLog(object sender, RoutedEventArgs args)
        {
            try
            {
                string path = Path.Combine(LocalRoot, "Logs", "Revit2024.log");
                LogTitle.Text = "Последние события KR.Rebar  ·  время UTC  ·  до 128 КБ";
                if (!File.Exists(path)) { LogView.Text = "Пока нет записей."; return; }
                using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    long start = Math.Max(0, input.Length - 131072);
                    input.Seek(start, SeekOrigin.Begin);
                    using (var reader = new StreamReader(input, Encoding.UTF8))
                    {
                        if (start > 0) reader.ReadLine();
                        LogView.Text = reader.ReadToEnd();
                    }
                }
                LogView.ScrollToEnd();
            }
            catch (Exception ex) { LogView.Text = "Журнал недоступен. " + ex.Message; }
        }

        private static string InspectRelease(string dir)
        {
            try
            {
                Version version = null;
                if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) return "пропущено перенаправление";
                foreach (var part in new[] { "Core", "Slabs", "UI", "Revit2024" })
                {
                    string name = "KR.Rebar." + part;
                    string path = Path.Combine(dir, name + ".dll");
                    if (!File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                        return "проверьте " + name;
                    var info = AssemblyName.GetAssemblyName(path);
                    if (info.Name != name || (version != null && version != info.Version)) return "несогласованные библиотеки";
                    version = info.Version;
                }
                return "Версия " + version + "  ·  4 библиотеки";
            }
            catch (Exception ex) { return "ошибка чтения " + ex.GetType().Name; }
        }

        private void CheckVersions(object sender, RoutedEventArgs args)
        {
            LogTitle.Text = "Диагностика локальных версий  ·  без обращения к сети";
            try
            {
                var text = new StringBuilder();
                text.AppendLine("Загруженная версия  " + typeof(TeamWindow).Assembly.GetName().Version);
                text.AppendLine(InstallDirectory).AppendLine();
                var releases = Path.Combine(LocalRoot, "Revit2024", "Releases");
                if (Directory.Exists(releases) && (File.GetAttributes(releases) & FileAttributes.ReparsePoint) == 0)
                {
                    foreach (var dir in Directory.EnumerateDirectories(releases, "v*").Take(32))
                        text.AppendLine(InspectRelease(dir) + "   " + Path.GetFileName(dir).Substring(0, Math.Min(12, Path.GetFileName(dir).Length))
                            + (string.Equals(InstallDirectory, dir, StringComparison.OrdinalIgnoreCase) ? "   ·   загружено" : ""));
                }
                else text.AppendLine("Каталог локальных выпусков не найден.");
                text.AppendLine().AppendLine("Для обновления закройте Revit и используйте установщик KR.Rebar.")
                    .AppendLine("Проверены имена и версии библиотек. Изменения не вносились.");
                LogView.Text = text.ToString();
                LogView.ScrollToHome();
            }
            catch (Exception ex) { LogView.Text = "Диагностика недоступна. " + ex.Message; }
        }

        private void OpenInstall(object sender, RoutedEventArgs args)
        {
            try
            {
                if (!Directory.Exists(InstallDirectory)) throw new DirectoryNotFoundException("Папка не найдена.");
                using (Process.Start(new ProcessStartInfo(InstallDirectory) { UseShellExecute = true, Verb = "open" })) { }
            }
            catch (Exception ex) { Note(ex.Message, true); }
        }

        private void CopyLog(object sender, RoutedEventArgs args)
        {
            try
            {
                string text = LogView.SelectionLength == 0 ? LogView.Text : LogView.SelectedText;
                if (text.Length == 0) return;
                Clipboard.SetText(text);
                Note("Текст скопирован.", false);
            }
            catch (Exception ex) { Note(ex.Message, true); }
        }
    }
}
