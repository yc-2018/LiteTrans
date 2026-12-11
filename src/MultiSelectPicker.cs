using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace LiteTrans
{
    /// <summary>
    /// 多选下拉按钮：按钮显示已勾选的引擎，点开后用复选框选择。
    /// 用于替代原来的「全部翻译 / 单选引擎」下拉框。
    /// </summary>
    public class MultiSelectPicker : Control
    {
        private readonly List<KeyValuePair<string, string>> _items = new List<KeyValuePair<string, string>>();
        private readonly List<string> _checkedKeys = new List<string>();
        private ToolStripDropDown _dropDown;
        private CheckedListBox _list;
        private bool _syncing;
        private bool _changed;
        private bool _hover, _down;

        /// <summary>用户关闭下拉框且勾选发生变化时触发。</summary>
        public event EventHandler SelectionCommitted;

        public MultiSelectPicker()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                   | ControlStyles.ResizeRedraw | ControlStyles.UserPaint
                   | ControlStyles.SupportsTransparentBackColor, true);
            Cursor = Cursors.Hand;
            Size = new Size(150, 26);
            Font = new Font("Microsoft YaHei UI", 8.5f);
        }

        /// <summary>当前候选引擎（key 为引擎标识，value 为显示名）。</summary>
        public IList<KeyValuePair<string, string>> Items { get { return _items; } }

        /// <summary>按候选顺序返回已勾选的引擎标识。</summary>
        public List<string> GetCheckedKeys()
        {
            var result = new List<string>();
            foreach (var item in _items)
                if (Contains(_checkedKeys, item.Key)) result.Add(item.Key);
            return result;
        }

        /// <summary>重建候选项并恢复勾选状态；没有任何勾选时默认勾第一项。</summary>
        public void SetItems(IEnumerable<KeyValuePair<string, string>> items, IEnumerable<string> checkedKeys)
        {
            _items.Clear();
            if (items != null) _items.AddRange(items);

            _checkedKeys.Clear();
            if (checkedKeys != null)
                foreach (var key in checkedKeys)
                    if (!string.IsNullOrWhiteSpace(key) && IndexOf(key) >= 0 && !Contains(_checkedKeys, key))
                        _checkedKeys.Add(key);

            if (_checkedKeys.Count == 0 && _items.Count > 0)
                _checkedKeys.Add(_items[0].Key);

            UpdateText();
            if (_dropDown != null) RebuildList();
        }

        private int IndexOf(string key)
        {
            for (int i = 0; i < _items.Count; i++)
                if (string.Equals(_items[i].Key, key, StringComparison.OrdinalIgnoreCase)) return i;
            return -1;
        }

        private static bool Contains(List<string> list, string key)
        {
            foreach (var item in list)
                if (string.Equals(item, key, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private void UpdateText()
        {
            var names = new List<string>();
            foreach (var item in _items)
                if (Contains(_checkedKeys, item.Key)) names.Add(item.Value);

            if (names.Count == 0) Text = "未选择引擎";
            else if (names.Count == 1) Text = names[0];
            else if (names.Count == 2) Text = names[0] + "、" + names[1];
            else if (names.Count == _items.Count) Text = "全部 " + names.Count + " 个";
            else Text = names[0] + " 等 " + names.Count + " 个";
            Invalidate();
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; _down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { _down = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }

        protected override void OnClick(EventArgs e)
        {
            base.OnClick(e);
            ShowDropDown();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var t = Theme.Current;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            var rect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            Color fill = _down ? t.Border : _hover ? t.Hover : t.Card;
            using (var path = AppIcon.Rounded(rect, 6f))
            {
                using (var b = new SolidBrush(fill)) g.FillPath(b, path);
                using (var p = new Pen(t.Border)) g.DrawPath(p, path);
            }

            int pad = Math.Max(6, Height / 4);
            var textRect = new Rectangle(pad, 0, Math.Max(0, Width - pad - 22), Height);
            TextRenderer.DrawText(g, Text, Font, textRect, t.Text,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter
                | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

            int cx = Width - 12;
            int cy = Height / 2;
            using (var p = new Pen(t.SubText, 1.4f))
            {
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                g.DrawLines(p, new[]
                {
                    new Point(cx - 4, cy - 2),
                    new Point(cx, cy + 2),
                    new Point(cx + 4, cy - 2),
                });
            }
        }

        private void EnsureDropDown()
        {
            if (_dropDown != null) return;

            _list = new CheckedListBox
            {
                CheckOnClick = true,
                BorderStyle = BorderStyle.None,
                IntegralHeight = false,
                Font = Font,
                BackColor = Theme.Current.Card,
                ForeColor = Theme.Current.Text,
                Width = Math.Max(Width, 190),
            };
            _list.ItemCheck += List_ItemCheck;

            var host = new ToolStripControlHost(_list)
            {
                Margin = Padding.Empty,
                Padding = Padding.Empty,
                AutoSize = false,
            };
            _dropDown = new ToolStripDropDown
            {
                AutoSize = true,
                Padding = Padding.Empty,
                DropShadowEnabled = true,
                BackColor = Theme.Current.Card,
            };
            _dropDown.Items.Add(host);
            _dropDown.Closed += DropDown_Closed;
        }

        private void ShowDropDown()
        {
            EnsureDropDown();
            _list.BackColor = Theme.Current.Card;
            _list.ForeColor = Theme.Current.Text;
            _dropDown.BackColor = Theme.Current.Card;
            RebuildList();
            _changed = false;
            _dropDown.Show(this, new Point(0, Height), ToolStripDropDownDirection.BelowRight);
        }

        private void RebuildList()
        {
            if (_list == null) return;

            _syncing = true;
            try
            {
                _list.BeginUpdate();
                _list.Items.Clear();
                foreach (var item in _items)
                    _list.Items.Add(item.Value, Contains(_checkedKeys, item.Key));
                _list.EndUpdate();

                int itemHeight = Math.Max(18, _list.ItemHeight);
                int width = Math.Max(Width, 190);
                int height = Math.Min(320, Math.Max(itemHeight + 6, _items.Count * itemHeight + 6));
                _list.Size = new Size(width, height);

                var host = _dropDown.Items.Count > 0 ? _dropDown.Items[0] as ToolStripControlHost : null;
                if (host != null) host.Size = _list.Size;
            }
            finally { _syncing = false; }
        }

        private void List_ItemCheck(object sender, ItemCheckEventArgs e)
        {
            if (_syncing || e.Index < 0 || e.Index >= _items.Count) return;

            string key = _items[e.Index].Key;
            bool wantChecked = e.NewValue == CheckState.Checked;

            if (wantChecked)
            {
                if (!Contains(_checkedKeys, key)) _checkedKeys.Add(key);
            }
            else
            {
                // 至少保留一个引擎，避免整条翻译链为空。
                if (_checkedKeys.Count <= 1) { e.NewValue = CheckState.Checked; return; }
                for (int i = _checkedKeys.Count - 1; i >= 0; i--)
                    if (string.Equals(_checkedKeys[i], key, StringComparison.OrdinalIgnoreCase))
                        _checkedKeys.RemoveAt(i);
            }

            _changed = true;
            UpdateText();
        }

        private void DropDown_Closed(object sender, ToolStripDropDownClosedEventArgs e)
        {
            bool changed = _changed;
            _changed = false;
            if (changed && SelectionCommitted != null)
                SelectionCommitted(this, EventArgs.Empty);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _dropDown != null)
            {
                _dropDown.Dispose();
                _dropDown = null;
                _list = null;
            }
            base.Dispose(disposing);
        }
    }
}
