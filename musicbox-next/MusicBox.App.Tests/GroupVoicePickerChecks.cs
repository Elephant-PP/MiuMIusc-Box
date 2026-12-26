using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using MusicBox.App;

static class GroupVoicePickerChecks
{
    public static void Run(MainWindow owner, Action<bool, string> check)
    {
        var trigger = (Button)owner.FindName("GroupVoiceButton");
        var name = (TextBlock)owner.FindName("GroupVoiceName");
        string prior = name.Text;

        void OpenAndChoose(bool commit)
        {
            owner.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
            {
                var dialog = owner.OwnedWindows.OfType<GroupVoiceWindow>().Single();
                try
                {
                    var search = (TextBox)dialog.FindName("SearchBox");
                    var choices = (ListBox)dialog.FindName("Choices");
                    var apply = (Button)dialog.FindName("ApplyButton");
                    var listen = (Button)dialog.FindName("ListenButton");
                    search.Text = "missing-voice-for-regression";
                    check(choices.Items.Count == 0 && !apply.IsEnabled && !listen.IsEnabled, "无匹配音色时禁止试听和应用");
                    var category = (ComboBox)dialog.FindName("CategoryBox");
                    category.SelectedItem = "配器方案";
                    var clear = (Button)dialog.FindName("ClearSearchButton");
                    clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    check(search.Text.Length == 0 && clear.Visibility == Visibility.Collapsed &&
                          Equals(category.SelectedItem, "配器方案") && choices.Items.Count > 1,
                          "清除搜索恢复当前分类的音色列表");
                    search.Text = "preset:crystal";
                    check(choices.Items.Count == 1, "可按分类和音色编号搜索配器方案");
                    choices.SelectedIndex = 0;
                    check(listen.IsEnabled && apply.IsEnabled && dialog.ChosenId == "preset:crystal", "候选音色可试听和应用");
                    if (commit) apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                finally { if (dialog.IsVisible) dialog.Close(); }
            });
            trigger.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        OpenAndChoose(false);
        check(name.Text == prior, "取消总体音色面板保留原配器");
        OpenAndChoose(true);
        check(name.Text == "MC 水晶八音盒", "总体音色入口应用到当前工程并显示方案");
        ((Button)owner.FindName("UndoButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        check(name.Text == prior, "从总体音色面板应用的方案可撤销");
    }
}
