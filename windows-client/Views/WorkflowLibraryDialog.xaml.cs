using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ComfyEverywhere.Helpers;
using ComfyEverywhere.Models;
using ComfyEverywhere.Services;

namespace ComfyEverywhere.Views;

public partial class WorkflowLibraryDialog : Window
{
    private readonly ComfyApiService _api;
    private readonly ServerProfile _profile;
    private List<WorkflowEntry> _all = new();

    public WorkflowEntry? SelectedWorkflow { get; private set; }

    public WorkflowLibraryDialog(ComfyApiService api, ServerProfile profile)
    {
        InitializeComponent();
        _api = api;
        _profile = profile;
        SourceInitialized += (_, _) => ThemeManager.ApplyWindowTitleBar(this, ThemeManager.IsDarkActive);
        Loaded += async (_, _) => await LoadListAsync();
    }

    private async Task LoadListAsync()
    {
        StatusLabel.Text = "正在从 ComfyUI 加载应用与工作流...";
        StatusLabel.Visibility = Visibility.Visible;
        WorkflowList.ItemsSource = null;
        try
        {
            _all = await _api.FetchWorkflowsAsync(_profile);
            ApplyFilter();
        }
        catch (Exception ex)
        {
            StatusLabel.Text = $"加载失败：{ex.Message}";
            StatusLabel.Visibility = Visibility.Visible;
        }
    }

    private void ApplyFilter()
    {
        var q = (SearchBox.Text ?? "").Trim();
        var filtered = string.IsNullOrEmpty(q)
            ? _all
            : _all.Where(w => w.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                              w.Path.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();

        WorkflowList.ItemsSource = filtered;
        if (filtered.Count == 0)
        {
            StatusLabel.Text = _all.Count == 0 ? "服务端 workflows 目录暂无保存的工作流" : "没有匹配的工作流";
            StatusLabel.Visibility = Visibility.Visible;
        }
        else
        {
            StatusLabel.Visibility = Visibility.Collapsed;
        }
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();
    private async void Refresh_Click(object sender, RoutedEventArgs e) => await LoadListAsync();

    private void WorkflowList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (WorkflowList.SelectedItem is WorkflowEntry entry)
        {
            SelectedWorkflow = entry;
            DialogResult = true;
        }
    }

    private void Load_Click(object sender, RoutedEventArgs e)
    {
        if (WorkflowList.SelectedItem is WorkflowEntry entry)
        {
            SelectedWorkflow = entry;
            DialogResult = true;
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
