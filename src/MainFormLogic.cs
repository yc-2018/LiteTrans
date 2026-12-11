using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;

namespace LiteTrans
{
    public partial class MainForm
    {
        /// <summary>热键/托盘唤起：定位窗口 → 取剪贴板 → 立刻翻译</summary>
        public void ShowUp(bool readClipboard)
        {
            Theme.Apply(C);

            // 取词必须赶在窗口显示之前：一旦自己成了前台窗口，对方的选区就没了
            string text = null;
            bool fromSelection = false;
            if (readClipboard && C.GrabSelection)
            {
                text = Selection.Grab(C.GrabWaitMs, C.RestoreClipboard);
                fromSelection = !string.IsNullOrWhiteSpace(text);
            }
            if (string.IsNullOrWhiteSpace(text) && readClipboard && C.ReadClipboardOnShow)
                text = SafeClipboardText();

            ApplyTheme();
            // 窗口句柄已就绪，这里才拿得到真实缩放；按它定尺寸再定位
            SyncDpi();
            PositionWindow();

            Show();
            WindowState = FormWindowState.Normal;
            // 窗口真正显示后 DPI 才稳定，再折算一次，兜住首次取值偏小的情况
            SyncDpi();
            Native.ForceForeground(this);

            // 子控件句柄在窗口显示后才存在，此时才能改原生滚动条外观
            Native.ApplyScrollbarTheme(_src, Theme.Current.Dark);
            Native.ApplyScrollbarTheme(_dst, Theme.Current.Dark);

            _fromSelection = fromSelection;

            if (!string.IsNullOrWhiteSpace(text))
            {
                _src.Text = TextPrep.Clean(text, C);
                _src.Select(0, 0);
                _src.ScrollToCaret();
                TranslateNow(_src.Text);
            }
            else
            {
                _src.Focus();
                _src.SelectAll();
                if (string.IsNullOrWhiteSpace(_src.Text))
                    SetStatus(C.GrabSelection
                        ? "没有选中文字，剪贴板也是空的 — 直接输入后按 Ctrl+Enter"
                        : "剪贴板为空，直接输入后按 Ctrl+Enter 翻译");
            }
        }

        /// <summary>托盘唤起：先显示窗口，再读取剪贴板，避免划词/UIA 查询挡住弹窗。</summary>
        public void ShowFromTray()
        {
            ShowUp(false);

            var text = SafeClipboardText();
            if (string.IsNullOrWhiteSpace(text)) return;

            _fromSelection = false;
            _src.Text = TextPrep.Clean(text, C);
            _src.Select(0, 0);
            _src.ScrollToCaret();
            TranslateNow(_src.Text);
        }

        private void PositionWindow()
        {
            var screen = Screen.FromPoint(Cursor.Position).WorkingArea;

            if (C.ShowPosition == "remember" && C.WinX >= 0 && C.WinY >= 0)
            {
                var pt = new Point(C.WinX, C.WinY);
                var screenOf = Screen.FromPoint(pt).WorkingArea;
                var remembered = new Rectangle(pt, new Size(Math.Max(D(420), D(C.WinW)), Math.Max(D(300), D(C.WinH))));
                if (screenOf.IntersectsWith(remembered))
                {
                    Location = pt;
                    return;
                }
            }

            if (C.ShowPosition == "cursor")
            {
                var p = Cursor.Position;
                int x = p.X - Width / 2, y = p.Y + 18;
                x = Math.Max(screen.Left, Math.Min(x, screen.Right - Width));
                y = Math.Max(screen.Top, Math.Min(y, screen.Bottom - Height));
                Location = new Point(x, y);
                return;
            }

            Location = new Point(
                screen.Left + (screen.Width - Width) / 2,
                screen.Top + (screen.Height - Height) / 2);
        }

        /// <summary>剪贴板偶发被其他进程占用，重试几次</summary>
        private static string SafeClipboardText()
        {
            for (int i = 0; i < 5; i++)
            {
                try { if (Clipboard.ContainsText()) return Clipboard.GetText(); return null; }
                catch { Thread.Sleep(40); }
            }
            return null;
        }

        public void SetSource(string text)
        {
            _src.Text = text ?? "";
        }

        public void HideToTray()
        {
            Speech.Stop();
            StopLoadingDisplay();
            if (C.ShowPosition == "remember" && WindowState == FormWindowState.Normal)
            {
                C.WinX = Location.X; C.WinY = Location.Y;
            }
            if (WindowState == FormWindowState.Normal)
            {
                // 配置里统一存 96 DPI 设计值，换缩放后不会被二次放大。
                // 用实时 DPI 而不是字段值：收起窗口可能发生在首次折算之前。
                float dpi = Math.Max(0.01f, UiScale.Factor(this));
                int w = (int)Math.Round(Width / dpi);
                int h = (int)Math.Round(Height / dpi);
                // 窗口停在最小尺寸时多半是还没完成布局，别用它覆盖用户设置的尺寸
                if (w > 420 || h > 300)
                {
                    C.WinW = Math.Max(420, w);
                    C.WinH = Math.Max(300, h);
                }
            }
            C.Save();
            Hide();
        }

        // ================== 翻译 ==================
        public void TranslateNow(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) { SetStatus("没有可翻译的内容"); return; }

            var cfgSnapshot = C.Clone();
            var engines = GetSelectedEngineKeys(cfgSnapshot);
            if (engines.Count == 0)
            {
                SetStatus("请先勾选至少一个翻译引擎");
                return;
            }

            bool multi = engines.Count > 1;
            if (multi) EnsureAllEnginesWindowHeight();

            int seq = ++_reqSeq;
            _btnTrans.Enabled = false;
            _btnTrans.Text = "翻译中";
            BeginLoadingDisplay();
            SetStatus(multi
                ? "正在请求 " + engines.Count + " 个引擎 …"
                : "正在请求 " + EngineName(engines[0]) + " …");

            if (multi)
            {
                var completed = new List<TransResult>();
                var completedLock = new object();
                int pending = engines.Count;
                for (int i = 0; i < engines.Count; i++)
                {
                    string engine = engines[i];
                    ThreadPool.QueueUserWorkItem(delegate
                    {
                        TransResult item;
                        try
                        {
                            // Each request gets its own clone because normalization assigns
                            // provider IDs and must not mutate another request's snapshot.
                            var localCfg = cfgSnapshot.Clone();
                            item = Translator.TranslateWithEngine(text, localCfg, engine);
                            if (string.IsNullOrWhiteSpace(item.Engine)) item.Engine = engine;
                        }
                        catch (Exception ex)
                        {
                            item = new TransResult
                            {
                                Source = text,
                                TgtLang = Translator.DecideTarget(text, cfgSnapshot),
                                Engine = engine,
                                Error = Http.DescribeError(ex)
                            };
                        }

                        List<TransResult> snapshot;
                        bool done;
                        lock (completedLock)
                        {
                            // 按完成先后加入快照，先返回的引擎先显示。
                            completed.Add(item);
                            done = Interlocked.Decrement(ref pending) == 0;
                            snapshot = new List<TransResult>(completed);
                            // 在同一把锁内提交 UI 更新，保证显示顺序与完成顺序一致。
                            CompleteAllEnginesProgress(seq, snapshot, engines.Count, done);
                        }
                    });
                }
                return;
            }

            string singleEngine = engines[0];
            ThreadPool.QueueUserWorkItem(delegate
            {
                TransResult item;
                try
                {
                    var localCfg = cfgSnapshot.Clone();
                    item = Translator.TranslateWithEngine(text, localCfg, singleEngine);
                    if (string.IsNullOrWhiteSpace(item.Engine)) item.Engine = singleEngine;
                }
                catch (Exception ex) { item = new TransResult { Source = text, Engine = singleEngine, Error = Http.DescribeError(ex) }; }
                var results = new List<TransResult> { item };
                CompleteTranslation(seq, results, false);
            });
        }

        /// <summary>读取配置中实际勾选且当前可用的引擎；旧配置为空时回退到第一个可用引擎。</summary>
        private List<string> GetSelectedEngineKeys(Config cfg)
        {
            var available = Translator.GetConfiguredEngineKeys(cfg);
            var result = new List<string>();
            if (cfg.SelectedEngines != null)
            {
                foreach (var key in cfg.SelectedEngines)
                {
                    if (string.IsNullOrWhiteSpace(key)) continue;
                    if (!ContainsEngine(available, key)) continue;
                    if (!ContainsEngine(result, key)) result.Add(key);
                }
            }
            if (result.Count == 0 && available.Count > 0) result.Add(available[0]);
            return result;
        }

        private void CompleteAllEnginesProgress(int seq, List<TransResult> results,
            int total, bool done)
        {
            try
            {
                BeginInvoke((MethodInvoker)delegate
                {
                    if (seq != _reqSeq) return;
                    // 首个完成结果出现后立即停掉加载动画，避免下一帧覆盖译文。
                    StopLoadingDisplay();
                    _lastResults = results;
                    _last = FirstSuccessful(results);
                    RenderResults(results, true);

                    int success = 0;
                    foreach (var r in results)
                        if (r != null && r.Ok) success++;
                    SetStatus("多引擎 · 已完成 " + results.Count + "/" + total
                        + " · 成功 " + success + (done ? "" : " · 翻译中…"));

                    if (done)
                    {
                        _btnTrans.Enabled = true;
                        _btnTrans.Text = "翻译";
                        StopLoadingDisplay();
                        AfterTranslate(_last);
                    }
                });
            }
            catch { }
        }

        /// <summary>多引擎结果会纵向堆叠，自动给译文区留出更多空间。</summary>
        private void EnsureAllEnginesWindowHeight()
        {
            var screen = Screen.FromControl(this).WorkingArea;
            int engineCount = GetSelectedEngineKeys(C).Count;
            int desired = Math.Max(D(560), D(360) + engineCount * D(70));
            desired = Math.Min(desired, screen.Height);
            if (Height >= desired) return;

            int newTop = Top;
            if (newTop + desired > screen.Bottom) newTop = screen.Bottom - desired;
            if (newTop < screen.Top) newTop = screen.Top;
            SetBounds(Left, newTop, Width, desired);
        }

        private void CompleteTranslation(int seq, List<TransResult> results, bool allEngines)
        {
            try
            {
                BeginInvoke((MethodInvoker)delegate
                {
                    if (seq != _reqSeq) return;           // 已有更新的请求，丢弃
                    _btnTrans.Enabled = true;
                    _btnTrans.Text = "翻译";
                    StopLoadingDisplay();
                    _lastResults = results;
                    _last = FirstSuccessful(results);
                    RenderResults(results, allEngines);
                    AfterTranslate(_last);
                });
            }
            catch { }
        }

        private static TransResult FirstSuccessful(List<TransResult> results)
        {
            if (results == null) return null;
            foreach (var result in results)
                if (result != null && result.Ok) return result;
            return results.Count > 0 ? results[0] : null;
        }

        private void AfterTranslate(TransResult r)
        {
            if (r == null || !r.Ok) return;

            if (C.AutoCopyResult)
            {
                try { Clipboard.SetText(r.Text); } catch { }
            }
            if (C.AutoSpeak && r.Source.Length <= C.AutoSpeakMaxLen)
            {
                // 单词读原文（学发音），句子读译文
                Speech.Speak(TextPrep.IsSingleWord(r.Source) ? r.Source : r.Text, C);
            }
            History.Add(r, C);
        }

        private void SetStatus(string s)
        {
            _status.Text = s;
        }

        private string EngineName(string e)
        {
            return Translator.EngineDisplay(e, C);
        }
    }
}
