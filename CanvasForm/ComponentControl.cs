using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace PowerSimBuilder
{
    /// <summary>
    /// コンポーネント表示用コントロールクラス
    /// 作成日: 2025-08-12
    /// 注意点: コンポーネントのUI表示とインタラクションを担当
    /// </summary>
    public partial class ComponentControl : UserControl
    {
        // ポート描画サイズとヒットエリアの拡大
        public const int PortRadius = 8; // 描画半径
        public const int HitTestRadius = 12; // ヒットテスト半径

        // コンポーネントの基本サイズ（推奨サイズ）
        public const int BaseWidth = 180;
        public const int BaseHeight = 40; // 基本高さ（ポート以外の部分）
        public const int PortSpacing = 26; // ポート間の間隔 (>= 2 * HitTestRadius = 24px to avoid overlap)

        // マウス位置追跡用フィールド追加
        private string _hoveredPort = null;
        private bool _isInputPortHovered = false;
        private ToolTip _hoverToolTip;
        private string _lastTooltipText = "";

        // イベント定義
        public event EventHandler SelectedChanged;
        public event EventHandler<PortEventArgs> PortClicked;
        public event EventHandler DoubleClicked;

        private bool _selected;

        /// <summary>
        /// コンポーネント記述子
        /// 注意点: タイプ、パラメータ、ポート情報を含む
        /// </summary>
        public ComponentDescriptor Descriptor { get; private set; }

        /// <summary>
        /// Replaces this component's descriptor after an internal subsystem edit
        /// while keeping compatible parameter overrides and recalculating size.
        /// </summary>
        internal void ApplyUpdatedDescriptor(ComponentDescriptor updated)
        {
            if (updated == null) return;
            Descriptor = updated;

            var validNames = new HashSet<string>(StringComparer.Ordinal);
            if (updated.Parameters != null)
            {
                foreach (var p in updated.Parameters)
                {
                    validNames.Add(p.Name);
                    if (!Parameters.ContainsKey(p.Name))
                    {
                        Parameters[p.Name] = p.DefaultValue;
                    }
                }
            }

            var obsolete = new List<string>();
            foreach (var key in Parameters.Keys)
            {
                if (!validNames.Contains(key))
                    obsolete.Add(key);
            }
            foreach (var key in obsolete)
            {
                Parameters.Remove(key);
            }

            CalculateOptimalSize();
            Invalidate();
        }

        /// <summary>
        /// パラメータ辞書
        /// </summary>
        public Dictionary<string, object> Parameters { get; } = new Dictionary<string, object>();

        /// <summary>
        /// インスタンス名
        /// 注意点: シミュレーションコード内で使用
        /// </summary>
        private string _instanceName = "comp";
        private readonly Dictionary<string, CanvasPlotBadgeInfo> _plotBadges =
            new Dictionary<string, CanvasPlotBadgeInfo>(StringComparer.OrdinalIgnoreCase);
        private int _subsystemChildPlotCount;
        private readonly Dictionary<string, BoundaryPortBadgeInfo> _boundaryBadges =
            new Dictionary<string, BoundaryPortBadgeInfo>(StringComparer.OrdinalIgnoreCase);
        private string _focusedPortKey;
        private Color _focusedPortColor = Color.Gold;

        public string RightClickedPort { get; private set; }
        public bool RightClickedPortIsInput { get; private set; }

        public string InstanceName
        {
            get { return _instanceName; }
            set
            {
                _instanceName = value;
                if (!string.IsNullOrEmpty(value))
                {
                    this.Name = value;
                    this.AccessibleName = value;
                }
            }
        }

        /// <summary>
        /// 選択状態
        /// 注意点: true時は赤枠で表示
        /// </summary>
        public bool IsSelected
        {
            get => _selected;
            set
            {
                if (_selected != value)
                {
                    _selected = value;
                    Invalidate();
                    SelectedChanged?.Invoke(this, EventArgs.Empty);
                }
            }
        }

        /// <summary>
        /// コンストラクタ
        /// 注意点: ディスクリプタからコンポーネントを初期化
        /// </summary>
        public ComponentControl(ComponentDescriptor descriptor)
        {
            Descriptor = descriptor;
            InitializeComponent();
            _hoverToolTip = new ToolTip(components) { InitialDelay = 250, AutoPopDelay = 10000 };
            InitializeParameters();
            InitializeEvents();
            CalculateOptimalSize();

            // ダブルクリックイベント登録
            this.DoubleClick += (s, e) => DoubleClicked?.Invoke(this, EventArgs.Empty);
        }

        public Rectangle GetInputPortBounds(int index)
        {
            // Port coordinate fix: X matches OnPaint (client PortRadius from left)
            float ratio = (index + 1f) / (Descriptor.InputPorts.Length + 1);
            int yPos = (int)(Height * ratio);
            return new Rectangle(Left + PortRadius - 5, Top + yPos - 5, 10, 10);
        }

        public Rectangle GetOutputPortBounds(int index)
        {
            // Port coordinate fix: X matches OnPaint (client Width - PortRadius from right)
            float ratio = (index + 1f) / (Descriptor.OutputPorts.Length + 1);
            int yPos = (int)(Height * ratio);
            return new Rectangle(Left + Width - PortRadius - 5, Top + yPos - 5, 10, 10);
        }

        /// <summary>
        /// ポート初期化（ダミー）
        /// 注意点: デザイナー互換用
        /// </summary>
        private void InitializeParameters()
        {
            foreach (var param in Descriptor.Parameters)
            {
                Parameters[param.Name] = param.DefaultValue;
            }
        }

        /// <summary>
        /// イベントハンドラを初期化
        /// 注意点: マウスイベントを登録
        /// </summary>
        private void InitializeEvents()
        {
            this.MouseDown += ComponentControl_MouseDown;
        }

        /// <summary>
        /// パラメータを初期化
        /// 注意点: ディスクリプタのデフォルト値を設定
        /// </summary>
        public void InitializePortsDummy()
        {
            // 座標非依存アーキテクチャでは不要
        }

        /// <summary>
        /// 最適なサイズを計算
        /// </summary>
        private void CalculateOptimalSize()
        {
            // レイアウトを一時停止
            this.SuspendLayout();

            try
            {
                int maxPorts = Math.Max(
                    Descriptor.InputPorts?.Length ?? 0,
                    Descriptor.OutputPorts?.Length ?? 0
                );

                // 基本高さ + ポート数に応じた追加高さ
                int calculatedHeight = BaseHeight + (maxPorts * PortSpacing);

                // 最小高さを確保（少なくとも100ピクセル）
                this.Size = new Size(BaseWidth, Math.Max(calculatedHeight, 100));
            }
            finally
            {
                // レイアウトを再開
                this.ResumeLayout(true);
                this.PerformLayout();
            }
        }
        /// <summary>
        /// 円内にポイントがあるか判定
        /// </summary>
        private bool IsPointInCircle(Point point, Point center, int radius)
        {
            int dx = point.X - center.X;
            int dy = point.Y - center.Y;
            return (dx * dx + dy * dy) <= (radius * radius);
        }

        /// <summary>
        /// マウスダウンイベント処理
        /// </summary>
        internal bool TryFindPortAt(Point location, out string portName, out bool isInput)
        {
            if (Descriptor?.InputPorts != null)
            {
                for (int i = 0; i < Descriptor.InputPorts.Length; i++)
                {
                    float ratio = (i + 1f) / (Descriptor.InputPorts.Length + 1);
                    int yPos = (int)(Height * ratio);
                    var portCenter = new Point(PortRadius, yPos);
                    if (IsPointInCircle(location, portCenter, HitTestRadius))
                    {
                        portName = Descriptor.InputPorts[i];
                        isInput = true;
                        return true;
                    }
                }
            }
            if (Descriptor?.OutputPorts != null)
            {
                for (int i = 0; i < Descriptor.OutputPorts.Length; i++)
                {
                    float ratio = (i + 1f) / (Descriptor.OutputPorts.Length + 1);
                    int yPos = (int)(Height * ratio);
                    var portCenter = new Point(Width - PortRadius * 2, yPos);
                    if (IsPointInCircle(location, portCenter, HitTestRadius))
                    {
                        portName = Descriptor.OutputPorts[i];
                        isInput = false;
                        return true;
                    }
                }
            }
            portName = null;
            isInput = false;
            return false;
        }

        internal void SetPlotBadges(
            IEnumerable<CanvasPlotBadgeInfo> badges,
            string focusedPortKey = null,
            Color? focusedColor = null)
        {
            _plotBadges.Clear();
            _subsystemChildPlotCount = 0;
            if (badges != null)
            {
                foreach (var b in badges)
                {
                    if (b == null || string.IsNullOrWhiteSpace(b.Port)) continue;
                    if (!string.IsNullOrEmpty(b.Component) && b.Component.Contains('/'))
                    {
                        _subsystemChildPlotCount++;
                        continue;
                    }
                    var sec = string.IsNullOrEmpty(b.Section) ? "outputs" : b.Section.ToLowerInvariant();
                    _plotBadges[sec + "|" + b.Port] = b;
                }
            }
            _focusedPortKey = focusedPortKey;
            if (focusedColor.HasValue)
                _focusedPortColor = focusedColor.Value;
            Invalidate();
        }

        internal void SetBoundaryPortBadges(IEnumerable<BoundaryPortBadgeInfo> badges)
        {
            _boundaryBadges.Clear();
            if (badges != null)
            {
                foreach (var b in badges)
                {
                    if (b == null || string.IsNullOrWhiteSpace(b.Port)) continue;
                    var sec = b.IsInput ? "inputs" : "outputs";
                    _boundaryBadges[sec + "|" + b.Port] = b;
                }
            }
            Invalidate();
        }

        private void ComponentControl_MouseDown(object sender, MouseEventArgs e)
        {
            this.Focus();
            // Right-click: only update selection, never start port/connection operations.
            // Ensures IsSelected is set even when the click lands on a port, so the
            // context menu Delete always targets the correct component.
            if (e.Button != MouseButtons.Left)
            {
                if (TryFindPortAt(e.Location, out var hitPort, out bool hitIsInput))
                {
                    RightClickedPort = hitPort;
                    RightClickedPortIsInput = hitIsInput;
                }
                else
                {
                    RightClickedPort = null;
                    RightClickedPortIsInput = false;
                }
                IsSelected = true;
                BringToFront();
                // Right-click: show parent DesignCanvas ContextMenuStrip explicitly.
                ShowParentContextMenu(e.Location);
                return;
            }
            RightClickedPort = null;
            RightClickedPortIsInput = false;
            bool portClicked = false;

            // 入力ポートチェック
            if (Descriptor.InputPorts != null)
            {
                for (int i = 0; i < Descriptor.InputPorts.Length; i++)
                {
                    // Port coordinate fix
                    float ratio = (i + 1f) / (Descriptor.InputPorts.Length + 1);
                    int yPos = (int)(Height * ratio);
                    var portCenter = new Point(PortRadius, yPos);

                    if (IsPointInCircle(e.Location, portCenter, HitTestRadius))
                    {
                        PortClicked?.Invoke(this, new PortEventArgs(Descriptor.InputPorts[i]));
                        portClicked = true;
                        break;
                    }
                }
            }

            // 出力ポートチェック
            if (!portClicked && Descriptor.OutputPorts != null)
            {
                for (int i = 0; i < Descriptor.OutputPorts.Length; i++)
                {
                    // Port coordinate fix
                    float ratio = (i + 1f) / (Descriptor.OutputPorts.Length + 1);
                    int yPos = (int)(Height * ratio);
                    var portCenter = new Point(Width - PortRadius * 2, yPos);

                    if (IsPointInCircle(e.Location, portCenter, HitTestRadius))
                    {
                        PortClicked?.Invoke(this, new PortEventArgs(Descriptor.OutputPorts[i]));
                        portClicked = true;
                        break;
                    }
                }
            }

            // ポートがクリックされなかった場合のみ選択状態を更新
            if (!portClicked)
            {
                IsSelected = true;
                BringToFront();
            }
        }

        /// <summary>
        /// 右クリック時に親 DesignCanvas の ContextMenuStrip を表示する。
        /// 理由: UserControl は WM_CONTEXTMENU を親にバブルさせないため、明示的に Show() を呼ぶ。
        /// </summary>
        private void ShowParentContextMenu(System.Drawing.Point clientLocation)
        {
            Control p = this.Parent;
            while (p != null && !(p is DesignCanvas))
                p = p.Parent;
            if (p != null && p.ContextMenuStrip != null)
            {
                System.Drawing.Point screenPt = this.PointToScreen(clientLocation);
                p.ContextMenuStrip.Show(screenPt);
            }
        }

        /// <summary>
        /// マウス移動イベント処理
        /// </summary>
        public void HandleMouseMove(MouseEventArgs e)
        {
            bool portHovered = false;

            // 入力ポートホバーチェック
            if (Descriptor.InputPorts != null)
            {
                for (int i = 0; i < Descriptor.InputPorts.Length; i++)
                {
                    // Port coordinate fix
                    float ratio = (i + 1f) / (Descriptor.InputPorts.Length + 1);
                    int yPos = (int)(Height * ratio);
                    var portCenter = new Point(PortRadius, yPos);

                    if (IsPointInCircle(e.Location, portCenter, HitTestRadius))
                    {
                        _hoveredPort = Descriptor.InputPorts[i];
                        _isInputPortHovered = true;
                        portHovered = true;
                        Cursor = Cursors.Hand;
                        break;
                    }
                }
            }

            // 出力ポートホバーチェック
            if (!portHovered && Descriptor.OutputPorts != null)
            {
                for (int i = 0; i < Descriptor.OutputPorts.Length; i++)
                {
                    // Port coordinate fix
                    float ratio = (i + 1f) / (Descriptor.OutputPorts.Length + 1);
                    int yPos = (int)(Height * ratio);
                    var portCenter = new Point(Width - PortRadius * 2, yPos);

                    if (IsPointInCircle(e.Location, portCenter, HitTestRadius))
                    {
                        _hoveredPort = Descriptor.OutputPorts[i];
                        _isInputPortHovered = false;
                        portHovered = true;
                        Cursor = Cursors.Hand;
                        break;
                    }
                }
            }

            // ポート上でない場合
            if (!portHovered)
            {
                _hoveredPort = null;
                Cursor = Cursors.Default;
            }

            UpdateHoverTooltip(_hoveredPort, _isInputPortHovered);
            Invalidate();
        }

        private void UpdateHoverTooltip(string portName, bool isInput)
        {
            if (_hoverToolTip == null || Descriptor == null) return;
            string nextTip = "";
            if (!string.IsNullOrEmpty(portName))
            {
                var dir = isInput ? "input" : "output";
                PortMetadata meta = null;
                if (Descriptor.PortMetadataList != null)
                {
                    foreach (var m in Descriptor.PortMetadataList)
                    {
                        if (string.Equals(m.Direction, dir, StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(m.Name, portName, StringComparison.Ordinal))
                        {
                            meta = m;
                            break;
                        }
                    }
                }
                nextTip = $"{(isInput ? "Input" : "Output")}: {portName}";
                if (meta != null)
                {
                    if (!string.IsNullOrWhiteSpace(meta.Unit))
                        nextTip += $" [{meta.Unit}]";
                    if (!string.IsNullOrWhiteSpace(meta.Description))
                        nextTip += $" — {meta.Description}";
                    if (!string.IsNullOrWhiteSpace(meta.InternalPort) && meta.InternalPort != portName)
                        nextTip += $"\n({meta.InternalPort})";
                }
                if (isInput && string.Equals(Descriptor.Type, "ControllerBox", StringComparison.Ordinal) &&
                    Parameters != null && Parameters.TryGetValue("irq_bindings", out var rawIrq) && rawIrq != null)
                {
                    var bindingHint = FormatIrqBindingTooltipForPort(rawIrq.ToString(), portName);
                    if (!string.IsNullOrEmpty(bindingHint))
                        nextTip += "\n" + bindingHint;
                }
            }
            else if (!string.IsNullOrWhiteSpace(Descriptor.Description))
            {
                nextTip = $"{InstanceName} ({Descriptor.Name})\n{Descriptor.Description}";
            }

            if (!string.Equals(nextTip, _lastTooltipText, StringComparison.Ordinal))
            {
                _lastTooltipText = nextTip;
                _hoverToolTip.SetToolTip(this, nextTip);
            }
        }

        internal static string FormatIrqBindingTooltipForPort(string irqBindingsRaw, string portName)
        {
            if (string.IsNullOrWhiteSpace(irqBindingsRaw) || string.IsNullOrWhiteSpace(portName))
                return "";
            var parts = irqBindingsRaw.Split(new[] { ',', ';', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var p in parts)
            {
                var item = p.Trim();
                int arrow = item.IndexOf("->", StringComparison.Ordinal);
                if (arrow <= 0) continue;
                var lhs = item.Substring(0, arrow).Trim();
                if (!string.Equals(lhs, portName, StringComparison.Ordinal)) continue;
                var rhs = item.Substring(arrow + 2).Trim();
                return $"IRQ -> ISR: {rhs}";
            }
            return "";
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            HandleMouseMove(e);
        }

        /// <summary>
        /// 描画処理
        /// </summary>
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            e.Graphics.FillRectangle(Brushes.LightGray, ClientRectangle);

            // インスタンス名を描画
            using (var font = new Font("Arial", 8))
            {
                e.Graphics.DrawString(InstanceName, font, Brushes.Black, 10, 10);
            }

            if (string.Equals(Descriptor?.Type, "Subsystem", StringComparison.OrdinalIgnoreCase))
            {
                using (var subFont = new Font("Arial", 7f, FontStyle.Bold))
                using (var subBrush = new SolidBrush(Color.FromArgb(30, 95, 165)))
                {
                    var badgeText = "[Sub]";
                    var sz = e.Graphics.MeasureString(badgeText, subFont);
                    e.Graphics.DrawString(badgeText, subFont, subBrush, Width - sz.Width - 6, 8);
                }
            }

            // 選択状態を描画
            if (IsSelected)
            {
                using (var pen = new Pen(Color.Red, 2))
                {
                    e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
                }
            }

            // 入力ポート描画
            if (Descriptor.InputPorts != null)
            {
                for (int i = 0; i < Descriptor.InputPorts.Length; i++)
                {
                    // Port coordinate fix: ratio formula (consistent with CheckPortClick)
                    float ratio = (i + 1f) / (Descriptor.InputPorts.Length + 1);
                    int yPos = (int)(Height * ratio);
                    var portCenter = new Point(PortRadius, yPos);

                    bool isHovered = (_hoveredPort == Descriptor.InputPorts[i] && _isInputPortHovered);
                    string inKey = "inputs|" + Descriptor.InputPorts[i];
                    _plotBadges.TryGetValue(inKey, out var inBadge);
                    bool inFocused = string.Equals(_focusedPortKey, inKey, StringComparison.OrdinalIgnoreCase);

                    if (inBadge != null || _boundaryBadges.ContainsKey(inKey))
                    {
                        // Highlight boundary input ports with subtle green ring when not plotted
                    }
                    if (inFocused)
                    {
                        using (var focusPen = new Pen(_focusedPortColor, 3f))
                            e.Graphics.DrawEllipse(focusPen,
                                portCenter.X - PortRadius - 4,
                                portCenter.Y - PortRadius - 4,
                                (PortRadius + 4) * 2,
                                (PortRadius + 4) * 2);
                    }
                    else if (inBadge != null)
                    {
                        using (var badgePen = new Pen(inBadge.Color, 2.2f))
                            e.Graphics.DrawEllipse(badgePen,
                                portCenter.X - PortRadius - 2,
                                portCenter.Y - PortRadius - 2,
                                (PortRadius + 2) * 2,
                                (PortRadius + 2) * 2);
                    }
                    else if (_boundaryBadges.ContainsKey(inKey))
                    {
                        using (var extInPen = new Pen(Color.FromArgb(40, 145, 75), 2.2f))
                            e.Graphics.DrawEllipse(extInPen,
                                portCenter.X - PortRadius - 2,
                                portCenter.Y - PortRadius - 2,
                                (PortRadius + 2) * 2,
                                (PortRadius + 2) * 2);
                    }

                    using (var brush = new SolidBrush(isHovered ? Color.Cyan : Color.Blue))
                    {
                        e.Graphics.FillEllipse(brush,
                            portCenter.X - PortRadius,
                            portCenter.Y - PortRadius,
                            PortRadius * 2,
                            PortRadius * 2);
                    }
                    e.Graphics.DrawEllipse(Pens.Black,
                        portCenter.X - PortRadius,
                        portCenter.Y - PortRadius,
                        PortRadius * 2,
                        PortRadius * 2);

                    // ポート名を描画（省略表示）
                    string displayName = Descriptor.InputPorts[i];
                    if (displayName.Length > 12)
                    {
                        displayName = displayName.Substring(0, 10) + "..";
                    }
                    e.Graphics.DrawString(displayName, Font, Brushes.Black, 20, yPos - 7);
                }
            }

            // 出力ポート描画
            if (Descriptor.OutputPorts != null)
            {
                for (int i = 0; i < Descriptor.OutputPorts.Length; i++)
                {
                    // Port coordinate fix
                    float ratio = (i + 1f) / (Descriptor.OutputPorts.Length + 1);
                    int yPos = (int)(Height * ratio);
                    var portCenter = new Point(Width - PortRadius * 2, yPos);

                    bool isHovered = (_hoveredPort == Descriptor.OutputPorts[i] && !_isInputPortHovered);
                    string outKey = "outputs|" + Descriptor.OutputPorts[i];
                    _plotBadges.TryGetValue(outKey, out var outBadge);
                    bool outFocused = string.Equals(_focusedPortKey, outKey, StringComparison.OrdinalIgnoreCase);

                    if (outFocused)
                    {
                        using (var focusPen = new Pen(_focusedPortColor, 3f))
                            e.Graphics.DrawEllipse(focusPen,
                                portCenter.X - PortRadius - 4,
                                portCenter.Y - PortRadius - 4,
                                (PortRadius + 4) * 2,
                                (PortRadius + 4) * 2);
                    }
                    else if (outBadge != null)
                    {
                        using (var badgePen = new Pen(outBadge.Color, 2.2f))
                            e.Graphics.DrawEllipse(badgePen,
                                portCenter.X - PortRadius - 2,
                                portCenter.Y - PortRadius - 2,
                                (PortRadius + 2) * 2,
                                (PortRadius + 2) * 2);
                    }
                    else if (_boundaryBadges.ContainsKey(outKey))
                    {
                        using (var extOutPen = new Pen(Color.FromArgb(0, 125, 165), 2.2f))
                            e.Graphics.DrawEllipse(extOutPen,
                                portCenter.X - PortRadius - 2,
                                portCenter.Y - PortRadius - 2,
                                (PortRadius + 2) * 2,
                                (PortRadius + 2) * 2);
                    }

                    using (var brush = new SolidBrush(isHovered ? Color.Cyan : Color.Green))
                    {
                        e.Graphics.FillEllipse(brush,
                            portCenter.X - PortRadius,
                            portCenter.Y - PortRadius,
                            PortRadius * 2,
                            PortRadius * 2);
                    }
                    e.Graphics.DrawEllipse(Pens.Black,
                        portCenter.X - PortRadius,
                        portCenter.Y - PortRadius,
                        PortRadius * 2,
                        PortRadius * 2);

                    // ポート名を描画（省略表示）
                    string displayName = Descriptor.OutputPorts[i];
                    if (displayName.Length > 12)
                    {
                        displayName = displayName.Substring(0, 10) + "..";
                    }

                    // テキストの幅を計算して右側に配置
                    SizeF textSize = e.Graphics.MeasureString(displayName, Font);
                    float textX = Width - textSize.Width - 30;
                    e.Graphics.DrawString(displayName, Font, Brushes.Black,
                        textX, yPos - 7);
                }
            }

            if (_subsystemChildPlotCount > 0)
            {
                using (var tagFont = new Font("Arial", 6.8f, FontStyle.Bold))
                using (var tagBg = new SolidBrush(Color.FromArgb(30, 102, 185)))
                {
                    var text = $"SubPlots:{_subsystemChildPlotCount}";
                    var sz = e.Graphics.MeasureString(text, tagFont);
                    var rect = new RectangleF(8, Height - sz.Height - 4, sz.Width + 6, sz.Height + 1);
                    e.Graphics.FillRectangle(tagBg, rect);
                    e.Graphics.DrawString(text, tagFont, Brushes.White, rect.X + 3, rect.Y + 1);
                }
            }
        }
    }
}
