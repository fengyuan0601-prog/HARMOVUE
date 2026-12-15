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
            AccessibleName = "播放队列"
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
        table.Columns.Add(new GlassGridTextColumn { HeaderText = "歌手 / 观看", FillWeight = 28 });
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
            var media = player.QueueItem(e.RowIndex);
            e.Value = e.ColumnIndex switch
            {
                1 => media?.Title ?? "文件已缺失的记录",
                2 => media == null ? "" : !media.InLibrary ? "文件已缺失" : media.Kind == "music" ? media.Artist : media.Watch,
                _ => media == null ? "" : DurationText(media.Duration)
            };
        };
        table.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0) SelectQueue(e.RowIndex); };
        table.KeyDown += (_, e) =>
        {
            if (table.CurrentCell == null) return;
            int row = table.CurrentCell.RowIndex;
            if (e.KeyCode == Keys.Enter) SelectQueue(row);
            else if (!player.Opening && e.KeyCode == Keys.Delete && e.Modifiers == Keys.None) RemoveQueueRow(row);
            else if (!player.Opening && e.KeyCode is Keys.Up or Keys.Down && e.Modifiers == Keys.Alt) MoveQueueRow(row, e.KeyCode == Keys.Up ? -1 : 1);
            else return;
            e.Handled = e.SuppressKeyPress = true;
        };
        table.CurrentCellChanged += (_, _) => UpdateQueueActions();
        table.CellMouseDown += (_, e) =>
        {
            if (e.RowIndex < 0 || e.Button != MouseButtons.Right) return;
            table.CurrentCell = table.Rows[e.RowIndex].Cells[1];
            int row = e.RowIndex;
            var menu = new ContextMenuStrip { BackColor = UiTheme.Surface, ForeColor = UiTheme.Ink };
            menu.Items.Add("播放", null, (_, _) => SelectQueue(row));
            bool ready = !player.Opening;
            menu.Items.Add("上移", null, (_, _) => MoveQueueRow(row, -1)).Enabled = ready && row > 0;
            menu.Items.Add("下移", null, (_, _) => MoveQueueRow(row, 1)).Enabled = ready && row + 1 < player.Session.Queue.Count;
            menu.Items.Add("从队列移除", null, (_, _) => RemoveQueueRow(row)).Enabled = ready && !IsPlayingRow(row);
            UiMenus.DisposeAfterClose(menu, this); menu.Show(Cursor.Position);
        };
        queueCountLabel = Caption("", 13, bold: true);
        queueCountLabel.Dock = DockStyle.Top;
        queueCountLabel.Height = 44;
        queueCountLabel.TextAlign = ContentAlignment.MiddleLeft;
        queueEmptyLabel = Caption("播放队列为空。在音乐库或视频库中选择内容开始播放。", 11, UiTheme.Muted);
        queueEmptyLabel.Dock = DockStyle.Fill;
        queueEmptyLabel.TextAlign = ContentAlignment.MiddleCenter;
        var actions = new GlassFlowPanel { Dock = DockStyle.Top, Height = 52, WrapContents = false, Padding = new Padding(0, 4, 0, 4) };
        queueRemove = QueueAction("移除", "\uE738", () => { if (table.CurrentCell != null) RemoveQueueRow(table.CurrentCell.RowIndex); }, "从队列移除所选 · Delete");
        queueUp = QueueAction("上移", "\uE74A", () => { if (table.CurrentCell != null) MoveQueueRow(table.CurrentCell.RowIndex, -1); }, "上移 · Alt+↑");
        queueDown = QueueAction("下移", "\uE74B", () => { if (table.CurrentCell != null) MoveQueueRow(table.CurrentCell.RowIndex, 1); }, "下移 · Alt+↓");
        queueClear = QueueAction("清空队列", "\uE894", ClearQueueWithConfirm, "清空队列；正在播放的条目会保留");
        actions.Controls.AddRange([queueRemove, queueUp, queueDown, queueClear]);
        host.Controls.AddRange([table, queueEmptyLabel, actions, queueCountLabel]);
        content.Controls.Add(host);
    }

    UiButton? queueRemove, queueUp, queueDown, queueClear;
    UiButton QueueAction(string text, string glyph, Action action, string tip)
    {
        var button = (UiButton)Button(text, action, text.Length > 2 ? 140 : 104, 38);
        button.Style = UiButtonStyle.Secondary; button.Glyph = glyph; button.Font = OwnedFont(9.5f);
        tips.SetToolTip(button, tip); button.AccessibleDescription = tip;
        return button;
    }
    bool IsPlayingRow(int row) => player.Current != null && row == player.Session.Index && store.State.Active == player.Current.Kind;
    void UpdateQueueActions()
    {
        if (queueGrid == null || queueRemove == null) return;
        int count = player.Opening ? 0 : player.Session.Queue.Count, row = queueGrid.CurrentCell?.RowIndex ?? -1;
        queueRemove.Enabled = row >= 0 && row < count && !IsPlayingRow(row);
        queueUp!.Enabled = row > 0 && row < count;
        queueDown!.Enabled = row >= 0 && row + 1 < count;
        queueClear!.Enabled = count > (player.Current != null ? 1 : 0);
    }
    void RemoveQueueRow(int row)
    {
        if (IsPlayingRow(row)) { ShowNotice(QueueNotice, "正在播放的条目不能移除。", NoticeLevel.Info, seconds: 4); return; }
        Try(() => { player.RemoveQueueAt(row); FocusQueueRow(row); });
    }
    void MoveQueueRow(int row, int delta)
    {
        Try(() => { if (player.MoveQueueItem(row, delta)) FocusQueueRow(row + delta); });
    }
    void FocusQueueRow(int row)
    {
        if (queueGrid is not { RowCount: > 0 } table) return;
        row = Math.Clamp(row, 0, table.RowCount - 1);
        table.CurrentCell = table.Rows[row].Cells[1];
        displayedQueueIndex = player.Session.Index;
        UpdateQueueActions();
    }
    void ClearQueueWithConfirm()
    {
        int count = player.Session.Queue.Count;
        if (count == 0) return;
        bool playing = player.Current != null;
        if (!ConfirmDestructive("清空播放队列", playing ? $"移除队列中除正在播放以外的 {count - 1} 项？\n\n媒体文件、歌单和收藏不受影响。" : $"移除队列中的 {count} 项？\n\n媒体文件、歌单和收藏不受影响。", "清空")) return;
        Try(player.ClearQueue);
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
        queueCountLabel!.Text = (player.IsStreaming ? "在线队列" : store.State.Active == "video" ? "视频队列" : "音乐队列") + $"  ·  {count:N0} 项";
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
        UpdateQueueActions();
        table.Invalidate();
    }
}
