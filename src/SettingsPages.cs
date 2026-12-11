using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Text;
using System.Windows.Forms;

namespace LiteTrans
{
    public partial class SettingsForm
    {
        private static List<KeyValuePair<string, string>> Opt(params string[] pairs)
        {
            var l = new List<KeyValuePair<string, string>>();
            for (int i = 0; i + 1 < pairs.Length; i += 2)
                l.Add(new KeyValuePair<string, string>(pairs[i], pairs[i + 1]));
            return l;
        }

        private void PageGeneral(PageBuilder p)
        {
            p.Section("快捷键");
            p.HotkeyField("翻译剪贴板", "Hotkey");
            p.HotkeyField("打开空白输入框", "HotkeyInput", true);
            p.Note("快捷键必须包含 Ctrl / Alt / Shift 之一；若提示被占用，换一个组合即可。");

            p.Section("启动");
            p.Switch("开机自动启动", "AutoStart", "写入当前用户启动项");
            p.Switch("启动后直接隐藏", "StartHidden", "不显示主窗口");
            p.Switch("只允许一个实例", "SingleInstance", "重复启动时唤起已有窗口");

            p.Section("窗口行为");
            p.Switch("按 Esc 收回托盘", "EscToTray");
            p.Switch("失去焦点时隐藏", "HideOnFocusLost", "点其他窗口就自动收起");
            p.Switch("窗口置顶", "TopMost");
            p.Switch("弹出时读取剪贴板", "ReadClipboardOnShow");
            p.Switch("复制即翻译", "MonitorClipboard", "监听剪贴板变化并自动弹出");
            p.Switch("译文自动写回剪贴板", "AutoCopyResult");
        }

        private void PageSelection(PageBuilder p)
        {
            p.Section("划词翻译");
            p.Switch("选中即翻译", "GrabSelection", "按热键时自动取走选中文字，不用先复制");
            p.Switch("用完还原剪贴板", "RestoreClipboard", "不覆盖你原本复制的内容");
            p.TextField("取词等待（毫秒）", "GrabWaitMs", 110);

            p.Section("工作方式");
            p.Note("按下热键时，程序优先直接读取选中的文字，这种方式不经过剪贴板、也不会产生按键副作用，"
                 + "浏览器、Office、记事本、编辑器等绝大多数程序都支持。");
            p.Note("少数程序（部分 PDF 阅读器、终端、老式控件）无法直接读取，此时会自动改为替你按一次 "
                 + "Ctrl+C 取词，取完立即把剪贴板还原成你原本的内容。");
            p.Note("若某个程序取词失败，把上面的取词等待调到 400~600 毫秒再试。"
                 + "没有选中任何文字时，会自动退回翻译剪贴板里的内容。");
        }

        private void PageAppearance(PageBuilder p)
        {
            p.Section("主题");
            p.Combo("配色方案", "Theme", Opt("auto", "跟随系统", "light", "浅色", "dark", "深色"));
            p.TextField("主题色", "Accent", 120);
            p.Note("主题色填 16 进制，例如 #4F8CFF。留空则使用默认蓝。");

            p.Section("字体与尺寸");
            p.Combo("界面字体", "FontFamily", FontOptions(), 220);
            p.Slider("字号", "FontSize", 10, 22, " pt");
            p.Slider("不透明度", "Opacity", 60, 100, " %");
            p.Switch("紧凑模式", "CompactMode", "原文区更矮，留更多空间给译文");

            p.Section("弹出位置");
            p.Combo("弹出时定位到", "ShowPosition",
                Opt("center", "屏幕中央", "cursor", "鼠标附近", "remember", "记住上次位置"));
        }

        private void PageTranslate(PageBuilder p)
        {
            p.Section("语言");
            p.Combo("目标语言", "TargetLang", Lang.All);
            p.Combo("反向语言", "PivotLang", Lang.All);
            var autoSwap = p.Switch("自动判断方向", "AutoSwapCJK", "根据文本在目标语言与反向语言间切换");
            // 旧设置页仍使用这个开关；只有实际切换时才改变顶部下拉框的模式，
            // 这样保存设置不会把“固定 → 反向”无意覆盖成固定目标。
            autoSwap.CheckedChanged += delegate
            {
                MarkTranslationModeTouched();
                _c.TranslationMode = autoSwap.Checked ? "auto" : "forward";
            };
            p.Note("例：目标=简体中文、反向=英语时，英文译成中文，中文则译成英文。主窗口左上角可直接选择自动判断或固定译入语言。");

            p.Section("引擎");
            _engineOptions = CreateEngineOptions();
            _engineCheckList = p.CheckList("翻译引擎", _engineOptions, _c.SelectedEngines, 118);
            p.AddCommit(delegate
            {
                var keys = GetCheckedEngineKeys();
                if (keys.Count == 0) return;
                _c.SelectedEngines = keys;
                _c.TranslateAllEngines = keys.Count == Translator.GetConfiguredEngineKeys(_c).Count;
                bool firstKnown = false;
                foreach (var key in keys)
                    if (string.Equals(key, _c.Engine, StringComparison.OrdinalIgnoreCase)) { firstKnown = true; break; }
                if (!firstKnown) _c.Engine = keys[0];
            });
            p.Switch("单词词典增强", "DictEnhance", "查单词时附带音标和分词性释义");
            p.TextField("请求超时（毫秒）", "TimeoutMs", 110);
            p.Note("勾选参与翻译的引擎，可以多选；主窗口底部也能随时调整。未勾选任何项时至少保留第一个可用引擎。");

            p.Section("剪贴板文本预处理");
            p.Switch("驼峰命名拆词", "SplitCamel", "getUserName → get User Name");
            p.Switch("下划线转空格", "UnderscoreToSpace");
            p.Switch("合并多余空白", "CollapseSpaces");
            p.Switch("接合排版换行", "JoinLineBreaks", "修复 PDF 复制出来的断行");
            p.Switch("去除注释符号", "StripCodeComment", "剥掉行首的 // # * 等");
        }

        private List<KeyValuePair<string, string>> CreateEngineOptions()
        {
            _c.NormalizeAiProviders();
            if (string.Equals(_c.Engine, "ai", StringComparison.OrdinalIgnoreCase))
                _c.Engine = Config.AiEngineKey(_c.FindAiProvider("ai"));

            var options = new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("microsoft", "微软翻译（免密钥，推荐）"),
                new KeyValuePair<string, string>("baidu", "百度翻译（需密钥）")
            };
            foreach (var provider in _c.AiProviders)
            {
                var key = Config.AiEngineKey(provider);
                var label = string.IsNullOrWhiteSpace(provider.Name) ? "AI 精翻" : provider.Name;
                if (!provider.Enabled) label += "（未启用）";
                else if (string.IsNullOrWhiteSpace(provider.Key) ||
                         string.IsNullOrWhiteSpace(provider.BaseUrl) ||
                         string.IsNullOrWhiteSpace(provider.Model)) label += "（未配置）";
                options.Add(new KeyValuePair<string, string>(key, label));
            }
            return options;
        }

        private List<string> GetCheckedEngineKeys()
        {
            var keys = new List<string>();
            if (_engineCheckList == null || _engineOptions == null) return keys;
            for (int i = 0; i < _engineOptions.Count && i < _engineCheckList.Items.Count; i++)
                if (_engineCheckList.GetItemChecked(i)) keys.Add(_engineOptions[i].Key);
            return keys;
        }

        private void RefreshEngineOptions()
        {
            if (_engineCheckList == null || _engineOptions == null) return;

            var checkedKeys = GetCheckedEngineKeys();
            var refreshed = CreateEngineOptions();
            _engineOptions.Clear();
            foreach (var option in refreshed) _engineOptions.Add(option);

            _engineCheckList.BeginUpdate();
            try
            {
                _engineCheckList.Items.Clear();
                bool anyChecked = false;
                for (int i = 0; i < _engineOptions.Count; i++)
                {
                    var option = _engineOptions[i];
                    bool isChecked = false;
                    foreach (var key in checkedKeys)
                        if (string.Equals(key, option.Key, StringComparison.OrdinalIgnoreCase)) { isChecked = true; break; }
                    _engineCheckList.Items.Add(option.Value, isChecked);
                    if (isChecked) anyChecked = true;
                }
                if (!anyChecked && _engineCheckList.Items.Count > 0)
                    _engineCheckList.SetItemChecked(0, true);
            }
            finally { _engineCheckList.EndUpdate(); }
        }

        private static List<KeyValuePair<string, string>> FontOptions()
        {
            var want = new[]
            {
                "Microsoft YaHei UI", "Microsoft YaHei", "Segoe UI Variable Text",
                "Segoe UI", "等线", "思源黑体 CN", "HarmonyOS Sans SC", "Sarasa UI SC", "SimSun"
            };
            var installed = new List<string>();
            try
            {
                using (var ifc = new InstalledFontCollection())
                    foreach (var f in ifc.Families) installed.Add(f.Name);
            }
            catch { }

            var list = new List<KeyValuePair<string, string>>();
            foreach (var w in want)
                if (installed.Count == 0 || installed.Contains(w))
                    list.Add(new KeyValuePair<string, string>(w, w));

            if (list.Count == 0)
                list.Add(new KeyValuePair<string, string>("Microsoft YaHei UI", "Microsoft YaHei UI"));
            return list;
        }
    }
}
