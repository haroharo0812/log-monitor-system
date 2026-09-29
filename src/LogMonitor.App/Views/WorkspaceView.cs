using LogMonitor.Core.Services;

namespace LogMonitor.App.Views;

/// <summary>
/// 左メニューから切り替える各画面の基底クラス。
/// 画面固有の処理は ActivateView / DeactivateView に書く。
/// </summary>
public abstract class WorkspaceView : UserControl
{
    protected WorkspaceView(AppServices services)
    {
        Services = services;
        Dock = DockStyle.Fill;
        BackColor = UiTheme.Background;
        Font = UiTheme.BaseFont;
        Padding = new Padding(16);
    }

    protected AppServices Services { get; }

    public abstract string ViewTitle { get; }

    public abstract string ViewDescription { get; }

    /// <summary>画面が表示されたとき。データの読み込みはここで行う。</summary>
    public virtual void ActivateView()
    {
    }

    /// <summary>画面が切り替わるとき。タイマーの停止などを行う。</summary>
    public virtual void DeactivateView()
    {
    }

    /// <summary>UI スレッドで実行する（バックグラウンド処理からの更新用）。</summary>
    protected void RunOnUi(Action action)
    {
        if (IsDisposed || !IsHandleCreated)
        {
            return;
        }

        if (InvokeRequired)
        {
            try
            {
                BeginInvoke(action);
            }
            catch (ObjectDisposedException)
            {
                // 画面が閉じられた後の通知は無視する
            }
        }
        else
        {
            action();
        }
    }

    protected static void ShowError(string message, Exception? ex = null)
        => MessageBox.Show(
            ex is null ? message : $"{message}{Environment.NewLine}{Environment.NewLine}{ex.Message}",
            "ログ監視システム",
            MessageBoxButtons.OK,
            MessageBoxIcon.Warning);

    protected static void ShowInfo(string message)
        => MessageBox.Show(message, "ログ監視システム", MessageBoxButtons.OK, MessageBoxIcon.Information);

    protected static bool Confirm(string message)
        => MessageBox.Show(message, "確認", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) == DialogResult.OK;

    /// <summary>
    /// 分割バーの位置を「領域に対する割合」で決める。
    /// 生成直後は実寸が決まっていないため、最初にサイズが確定したときに適用する。
    /// </summary>
    protected static void ApplySplitRatio(SplitContainer split, double ratio)
    {
        void Apply(object? sender, EventArgs e)
        {
            var size = split.Orientation == Orientation.Horizontal ? split.Height : split.Width;
            if (size <= 0)
            {
                return;
            }

            var max = size - split.Panel2MinSize - split.SplitterWidth;
            if (max <= split.Panel1MinSize)
            {
                return;
            }

            split.SplitterDistance = Math.Clamp((int)(size * ratio), split.Panel1MinSize, max);
            split.SizeChanged -= Apply;
        }

        split.SizeChanged += Apply;
    }

    /// <summary>画面上部の操作ボタンを並べるバーを作る。</summary>
    protected static FlowLayoutPanel CreateToolbar(params Control[] controls)
    {
        var panel = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 42,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Color.Transparent,
            Padding = new Padding(0, 4, 0, 4),
        };

        foreach (var control in controls)
        {
            control.Margin = new Padding(0, 0, 8, 0);
            panel.Controls.Add(control);
        }

        return panel;
    }
}
