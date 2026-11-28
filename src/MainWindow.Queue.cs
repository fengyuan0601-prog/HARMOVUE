// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

namespace LocalMedia;

public sealed partial class MainWindow
{
    GlassCanvas? queuePageHost;
    GlassDataGridView? queueGrid;
    Label? queueCountLabel, queueEmptyLabel;
    Session? displayedSession;
    int displayedQueueIndex = -1;

    void BuildQueuePage()
    {
        if (queuePageHost == null) CreateQueuePage();
        queuePageHost!.Visible = true;
        queuePageHost.BringToFront();
        UpdateQueuePage(forceSelection: true);
    }

    void CreateQueuePage()
    {
        var host = queuePageHost = new GlassCanvas { Dock = DockStyle.Fill };
        var table = queueGrid = new GlassDataGridView
        {
            Dock = DockStyle.Fill, VirtualMode = true, ReadOnly = true, MultiSelect = false,
            AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false,
            RowHeadersVisible = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            BackgroundColor = UiTheme.Surface, BorderStyle = BorderStyle.None, CellBorderStyle = DataGridViewCellBorderStyle.None,
            ColumnHeadersVisible = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            AccessibleName = "完整播放队列"
        };
        table.RowTemplate.Height = (int)(50 * DeviceDpi / 96f);
        table.DefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = UiTheme.Surface, ForeColor = UiTheme.Ink,
            SelectionBackColor = UiTheme.AccentSoft, SelectionForeColor = UiTheme.Ink,
            Padding = new Padding(12, 0, 4, 0), WrapMode = DataGridViewTriState.False
        };
        table.Columns.Add(new GlassGridTextColumn
        {
            HeaderText = "序号", AutoSizeMode = DataGridViewAutoSizeColumnMode.None,
            Width = (int)(68 * DeviceDpi / 96f), MinimumWidth = 54
        });
        table.Columns.Add(new GlassGridTextColumn { HeaderText = "标题", FillWeight = 48 });
        table.Columns.Add(new GlassGridTextColumn { HeaderText = "歌手 / 状态", FillWeight = 28 });
        table.Columns.Add(new GlassGridTextColumn
        {
            HeaderText = "时长", AutoSizeMode = DataGridViewAutoSizeColumnMode.None,
            Width = (int)(104 * DeviceDpi / 96f), MinimumWidth = 70,
            DefaultCellStyle = new DataGridViewCellStyle { Alignment = DataGridViewContentAlignment.MiddleRight, Padding = new Padding(0, 0, 24, 0) }
        });
        table.CellValueNeeded += (_, e) =>
        {
            var ids = player.Session.Queue;
            if ((uint)e.RowIndex >= (uint)ids.Count) return;
            if (e.ColumnIndex == 0) { e.Value = (e.RowIndex + 1).ToString(); return; }
            var media = store.FindById(ids[e.RowIndex]);
            e.Value = e.ColumnIndex switch
            {
                1 => media?.Title ?? "离线记录",
                2 => media == null ? "" : !media.InLibrary ? "文件已缺失" : media.Kind == "music" ? media.Artist : media.Watch,
                _ => media == null ? "" : DurationText(media.Duration)
            };
        };
        table.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0) SelectQueue(e.RowIndex); };
        table.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter || table.CurrentCell == null) return;
            e.Handled = e.SuppressKeyPress = true;
            SelectQueue(table.CurrentCell.RowIndex);
        };
        queueCountLabel = Caption("", 13, bold: true);
        queueCountLabel.Dock = DockStyle.Top;
        queueCountLabel.Height = 44;
        queueCountLabel.TextAlign = ContentAlignment.MiddleLeft;
        queueEmptyLabel = Caption("队列为空", 11, UiTheme.Muted);
        queueEmptyLabel.Dock = DockStyle.Fill;
        queueEmptyLabel.TextAlign = ContentAlignment.MiddleCenter;
        host.Controls.AddRange([table, queueEmptyLabel, queueCountLabel]);
        content.Controls.Add(host);
    }

    void RefreshQueue()
    {
        railQueueDirty = true;
        if (queuePageHost is { Visible: true }) UpdateQueuePage();
    }

    void UpdateQueuePage(bool forceSelection = false)
    {
        var rowSource = player.Session;
        int count = rowSource.Queue.Count;
        using var measurement = UiPerformance.Measure("queue_view_refresh", count: count);
        var table = queueGrid!;
        queueCountLabel!.Text = (store.State.Active == "video" ? "视频队列" : "音乐队列") + $"  ·  {count:N0} 项";
        if (table.RowCount != count)
        {
            table.CurrentCell = null;
            table.Rows.Clear();
            table.RowCount = count;
            forceSelection = true;
        }
        table.Visible = count > 0;
        queueEmptyLabel!.Visible = count == 0;
        if (count > 0 && (forceSelection || displayedSession != rowSource || displayedQueueIndex != rowSource.Index))
            table.CurrentCell = table.Rows[Math.Clamp(rowSource.Index, 0, count - 1)].Cells[1];
        displayedSession = rowSource;
        displayedQueueIndex = rowSource.Index;
        table.Invalidate();
    }
}
