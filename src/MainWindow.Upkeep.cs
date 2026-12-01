using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PulsePC.Services;

namespace PulsePC;

/// <summary>Обслуживание системы: возврат сброшенных настроек, плановая очистка, настройки графики игр.</summary>
public partial class MainWindow
{
    private void InitUpkeep()
    {
        AutoRestoreCheck.IsChecked = settings.AutoRestoreTweaks;
        // Плановая очистка — только по явному согласию (ключ clean.weekly.optin); прежнее «включено по умолчанию» не считается.
        AutoCleanCheck.IsChecked = Cleaner.WeeklyOptedIn(settings);
        AutoRestoreCheck.IsEnabled = AutoCleanCheck.IsEnabled = admin;
        // Оттенки рамок карточек (смесь двух кистей темы): отмеченная категория, сброшенная настройка, запись автозагрузки.
        PageClean.Resources["CleanOnEdge"] = PulsePC.Panels.CInk.Mix("Line", "Accent", 0.45);
        PageTweaks.Resources["TweakMissEdge"] = PulsePC.Panels.CInk.Mix("Line", "Warn", 0.6);
        StartupBody.Resources["StartupOnEdge"] = PulsePC.Panels.CInk.Mix("Line", "Ink1", 0.3);
        UpdateRevertedBar();
        UpdateAutoCleanText();
        UpdateCleanSelection();
    }

    // ================================================================== сброшенные настройки
    private void AutoRestoreCheck_Click(object sender, RoutedEventArgs e)
    {
        settings.AutoRestoreTweaks = AutoRestoreCheck.IsChecked == true;
        settings.Save();
    }

    private void UpdateRevertedBar()
    {
        var left = settings.RevertedTweaks ?? new List<string>();
        RevertedBar.Visibility = left.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        // В списке — русские названия настроек (ключи), на экран — перевод.
        RevertedText.Text = left.Count == 0 ? "" : L.F("Обновление Windows сбросило: {0}.", string.Join("; ", left.Select(L.T)));
        BtnRestoreTweaks.IsEnabled = admin;
        TweakPill.Text = L.F("обновление Windows сбросило {0}", Fmt.Plural(left.Count, "настройку", "настройки", "настроек"));
        TweakPill.Visibility = left.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        // Пометки «сброшено обновлением Windows» у карточек и жёлтые клетки счёта.
        PulsePC.Panels.RevertedConverter.Titles.Clear();
        foreach (var t in left) PulsePC.Panels.RevertedConverter.Titles.Add(t);
        foreach (var t in tweaks)
        {
            if (TweakList.ItemContainerGenerator.ContainerFromItem(t) is not ContentPresenter cp || cp.ContentTemplate == null) continue;
            if (cp.ContentTemplate.FindName("card", cp) is FrameworkElement card)
                System.Windows.Data.BindingOperations.GetBindingExpression(card, FrameworkElement.TagProperty)?.UpdateTarget();
            if (cp.ContentTemplate.FindName("RevChip", cp) is FrameworkElement chip)
                System.Windows.Data.BindingOperations.GetBindingExpression(chip, UIElement.VisibilityProperty)?.UpdateTarget();
        }
        UpdateTweakCells();
    }

    /// <summary>Клетки счёта «Оптимизации»: применена — тушью, сброшена обновлением Windows — охрой со штриховкой.</summary>
    private void UpdateTweakCells()
    {
        var reverted = settings.RevertedTweaks ?? new List<string>();
        TweakCells.SetStates(tweaks.Select(t => t.Applied == true ? 1 : reverted.Contains(t.Title) ? 2 : 0));
    }

    /// <summary>
    /// Вернуть сброшенное: переключатели этой страницы отметить и применить как обычно; перенесённые в разделы «Системы»
    /// (схема питания, ускорение мыши) — применить сразу тем же кодом, каким их возвращает сторож.
    /// </summary>
    private async void BtnRestoreTweaks_Click(object sender, RoutedEventArgs e)
    {
        if (applyingTweaks) return;
        var names = settings.RevertedTweaks ?? new List<string>();
        var moved = names.Where(n => !tweaks.Any(t => t.Title == n)).ToList();
        if (moved.Count > 0)
        {
            BtnRestoreTweaks.IsEnabled = false;
            BeginBusy();
            var back = await Task.Run(() =>
            {
                var done = new List<string>();
                foreach (var item in Tweaks.Watched(settings).Where(t => moved.Contains(t.Title)))
                {
                    try { item.Apply(); if (item.Check()) done.Add(item.Title); } catch { }
                }
                return done;
            });
            EndBusy();
            foreach (var title in back) Tweaks.Remember(settings, title, true);
            settings.Save();
            UpdateRevertedBar();
        }
        foreach (var t in tweaks.Where(t => names.Contains(t.Title) && t.Applied == false)) t.Desired = true;
        BtnApply_Click(sender, e);
    }

    // ================================================================== ссылка на пункт очистки
    /// <summary>Открыть «Очистку», где отмечен только этот пункт (ссылка из раздела «Сбои драйвера» для кэша шейдеров).</summary>
    private void OpenCleanFor(string title)
    {
        SelectTab(PgClean);
        if (cleanDrive != Cleaner.SystemDrive) SwitchCleanDrive(Cleaner.SystemDrive);
        var item = cleanAll.FirstOrDefault(i => i.Title == title);
        if (item == null) return;
        // Пришли за одним пунктом — остальные (корзина, кэш обновлений) не должны удалиться заодно.
        foreach (var i in cleanAll) i.Selected = i == item;
        if (!scanned && BtnScan.IsEnabled) BtnScan_Click(BtnScan, new RoutedEventArgs());
        else Motion.SetText(CleanSummary, L.F("Отмечен только пункт «{0}». Проверьте размер и нажмите «Очистить».", L.T(title)));
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (CleanList.ItemContainerGenerator.ContainerFromItem(item) is FrameworkElement row) row.BringIntoView();
        }), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    // ================================================================== плановая очистка
    private void AutoCleanCheck_Click(object sender, RoutedEventArgs e)
    {
        Cleaner.SetWeeklyOptIn(settings, AutoCleanCheck.IsChecked == true);
        settings.AutoCleanWeekly = AutoCleanCheck.IsChecked == true;
        settings.Save();
        UpdateAutoCleanText();
        // Пометка «раз в неделю» у карточек — только пока плановая очистка включена.
        var weekly = Cleaner.WeeklyItems(settings).Select(i => i.Title).ToHashSet();
        foreach (var i in cleanAll) i.Weekly = weekly.Contains(i.Title);
        CleanList.Items.Refresh();
    }

    private void UpdateAutoCleanText()
    {
        AutoCleanLast.Text = !admin ? L.T("Работает только с правами администратора.")
            : settings.LastAutoClean == DateTime.MinValue ? (Cleaner.WeeklyOptedIn(settings) ? L.T("Первая плановая очистка — через несколько минут после запуска.") : "")
            : Cleaner.WeeklyOptedIn(settings)
                ? L.F("Последняя плановая очистка — {0:d MMMM}, следующая — около {1:d MMMM}.", settings.LastAutoClean, settings.LastAutoClean.AddDays(7))
                : L.F("Последняя плановая очистка — {0:d MMMM}.", settings.LastAutoClean);
    }

    private bool autoCleaning;

    /// <summary>Раз в неделю — безопасные категории, только с правами администратора и не во время игры.</summary>
    private void CheckWeeklyClean()
    {
        if (!Cleaner.WeeklyOptedIn(settings) || !admin || autoCleaning || recorder.IsRecording || detectedGame != null) return;
        if ((DateTime.Now - settings.LastAutoClean).TotalDays < 7) return;
        autoCleaning = true;
        Task.Run(() =>
        {
            long freed = 0;
            foreach (var item in Cleaner.WeeklyItems(settings))
            {
                try { freed += item.Clean(); } catch (Exception ex) { Log.Error("плановая очистка: " + item.Title, ex); }
            }
            OnUi(() =>
            {
                autoCleaning = false;
                settings.LastAutoClean = DateTime.Now;
                settings.Save();
                UpdateAutoCleanText();
                UpdateDrives();
                if (settings.AlertsEnabled && freed >= 50L * 1024 * 1024)
                    tray.Notify(L.T("Плановая очистка"), L.F("Удалены временные файлы и старые журналы: освобождено {0}.", Fmt.Size(freed)));
            });
        });
    }

    // ================================================================== настройки графики игр
    private List<GameTune> tunes = new();
    private bool tuning;
    private string tuneMessage;   // итог применения: показывается после пересчёта списка

    private void BtnTuneRescan_Click(object sender, RoutedEventArgs e) => LoadTunes(notify: false);

    private bool tuneAgain;

    /// <summary>Найти игры и их настройки в фоне. notify — сообщить у часов о новых рекомендациях.</summary>
    private void LoadTunes(bool notify)
    {
        if (tuning) { tuneAgain = true; return; }
        tuning = true;
        string keep = (TuneList.SelectedItem as GameTune)?.Game;
        var snapshot = sessions.ToList();
        Task.Run(() =>
        {
            List<GameTune> found;
            try { found = GameTuning.Scan(GameLibrary.Load(), GameTuning.Profiles(snapshot), game => GameTuning.ParseMode(settings.Get(GameTuning.ModeKey(game)))); }
            catch { found = new List<GameTune>(); }
            OnUi(() =>
            {
                tuning = false;
                tunes = found;
                TuneList.ItemsSource = tunes;
                TuneEmpty.Text = tunes.Count == 0 ? L.T("Установленных игр не найдено. Программа ищет их в магазинах (Steam, Epic, GOG, Xbox и других) и на дисках; игру, которой нет в списке, можно добавить вручную на вкладке «Сессии».") : "";
                TuneEmpty.Visibility = tunes.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                TuneList.SelectedItem = tunes.FirstOrDefault(t => t.Game == keep) ?? tunes.FirstOrDefault();
                if (tuneMessage != null) { TuneResult.Text = tuneMessage; tuneMessage = null; }
                if (notify) NotifyNewTunes();
                // Пока искали, настройки сменили (применили или вернули): показать уже новые.
                if (tuneAgain) { tuneAgain = false; LoadTunes(notify: false); }
            });
        });
    }

    /// <summary>Новая игра (или новые рекомендации для неё) — один раз сообщить у часов.</summary>
    private void NotifyNewTunes()
    {
        var fresh = tunes.Where(t => t.CanEdit && t.Changes.Count > 0 && !settings.TuneNotified.Contains(t.Game)).ToList();
        if (fresh.Count == 0) return;
        settings.TuneNotified.AddRange(fresh.Select(t => t.Game));
        settings.Save();
        if (!settings.AlertsEnabled) return;
        string text = fresh.Count == 1
            ? L.F("Для {0} есть {1} по настройкам графики. Нажмите, чтобы посмотреть.", fresh[0].Game, Fmt.Plural(fresh[0].Changes.Count, "рекомендация", "рекомендации", "рекомендаций"))
            : L.F("Есть рекомендации по настройкам графики для {0}: {1}. Нажмите, чтобы посмотреть.", Fmt.Plural(fresh.Count, "игры", "игр", "игр"), string.Join(", ", fresh.Take(4).Select(t => t.Game)));
        tray.Notify(L.T("Настройки игр"), text, false, () =>
        {
            ShowFromTray();
            SelectTab(PgTweaks);
            TuneList.SelectedItem = fresh[0];
            Dispatcher.BeginInvoke(new Action(() => TuneDetail.BringIntoView()), System.Windows.Threading.DispatcherPriority.Loaded);
        });
    }

    private void TuneList_SelectionChanged(object sender, SelectionChangedEventArgs e) => ShowTune(TuneList.SelectedItem as GameTune);

    private void ShowTune(GameTune t)
    {
        if (t == null) { TuneDetail.Visibility = Visibility.Collapsed; return; }
        TuneDetail.Visibility = Visibility.Visible;
        TuneGame.Text = t.Game;
        TunePath.Text = t.ConfigPath != null ? $"{t.Engine} · {t.ConfigPath}" : t.Engine;
        TunePath.ToolTip = t.ConfigPath;
        // Упор — только там, где программа меняет файл игры; переключатель ставится без пересчёта.
        TuneModeBlock.Visibility = t.CanEdit ? Visibility.Visible : Visibility.Collapsed;
        settingTuneMode = true;
        (t.Mode == GameTuning.Performance ? TuneModeFps : t.Mode == GameTuning.Quality ? TuneModeQuality : TuneModeBalance).IsChecked = true;
        settingTuneMode = false;
        TuneBasis.Text = t.CanEdit ? t.Basis : "";
        TuneBasis.Visibility = t.CanEdit ? Visibility.Visible : Visibility.Collapsed;
        TuneChanges.ItemsSource = t.Changes;
        TuneNote.Text = t.CanEdit
            ? ((t.Changes.Count == 0 ? L.T("Всё, что программа проверяет в этой игре, уже настроено как надо.") + " " : "") + t.Note).Trim()
            : t.Note;
        TuneOk.Visibility = t.CanEdit && t.Changes.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        TuneNote.Foreground = (Brush)FindResource(t.Changes.Count > 0 || !t.CanEdit ? "Ink2" : "Ink1");
        TuneBackupNote.Visibility = t.HasBackup ? Visibility.Visible : Visibility.Collapsed;
        BtnTuneApply.Content = t.Changes.Count > 0 ? L.T("Применить отмеченные") + " · " + t.Changes.Count(c => c.Selected) : L.T("Применить отмеченные");
        BtnTuneApply.Visibility = t.CanEdit && t.Changes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var c in t.Changes) { c.PropertyChanged -= TuneChange_Changed; c.PropertyChanged += TuneChange_Changed; }
        BtnTuneRestore.Visibility = t.HasBackup ? Visibility.Visible : Visibility.Collapsed;
        TuneButtons.Visibility = BtnTuneApply.Visibility == Visibility.Visible || t.HasBackup ? Visibility.Visible : Visibility.Collapsed;
        TuneResult.Text = "";
        Motion.Reveal(TuneDetail, 0, 6);
    }

    /// <summary>Отметили или сняли рекомендацию — число на кнопке «Применить отмеченные».</summary>
    private void TuneChange_Changed(object sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (TuneList.SelectedItem is GameTune t && t.Changes.Count > 0)
            BtnTuneApply.Content = L.T("Применить отмеченные") + " · " + t.Changes.Count(c => c.Selected);
    }

    private bool settingTuneMode;

    /// <summary>Упор для выбранной игры: запомнить и пересчитать рекомендации (файл игры только читается).</summary>
    private void TuneMode_Checked(object sender, RoutedEventArgs e)
    {
        if (settingTuneMode || TuneList.SelectedItem is not GameTune t) return;
        int mode = sender == TuneModeFps ? GameTuning.Performance : sender == TuneModeQuality ? GameTuning.Quality : GameTuning.Balance;
        if (mode == t.Mode) return;
        settings.Set(GameTuning.ModeKey(t.Game), mode == GameTuning.Balance ? null : mode.ToString());
        settings.Save();
        try { GameTuning.Recompute(t, mode); }
        catch (Exception ex) { Log.Error("настройки игр: смена упора", ex); }
        TuneList.Items.Refresh();
        TuneList.SelectedItem = t;
        ShowTune(t);
    }

    private async void BtnTuneApply_Click(object sender, RoutedEventArgs e)
    {
        if (TuneList.SelectedItem is not GameTune t) return;
        var chosen = t.Changes.Where(c => c.Selected).ToList();
        if (chosen.Count == 0) { TuneResult.Text = L.T("Ничего не отмечено."); return; }
        BtnTuneApply.IsEnabled = false;
        BeginBusy();
        string result;
        try { result = await Task.Run(() => GameTuning.Apply(t, chosen)); }
        catch (Exception ex) { result = L.F("Не удалось записать файл: {0}", ex.Message); }
        finally { EndBusy(); BtnTuneApply.IsEnabled = true; }
        // Файл перечитывается: рекомендации пересчитаются, итог появится под ними.
        tuneMessage = result;
        LoadTunes(notify: false);
    }

    private async void BtnTuneRestore_Click(object sender, RoutedEventArgs e)
    {
        if (TuneList.SelectedItem is not GameTune t) return;
        BeginBusy();
        string result;
        try { result = await Task.Run(() => GameTuning.Restore(t)); }
        catch (Exception ex) { result = L.F("Не удалось восстановить файл из копии: {0}", ex.Message); }
        finally { EndBusy(); }
        tuneMessage = result;
        LoadTunes(notify: false);
    }
}
