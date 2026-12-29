using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Automation;

namespace DshTaskHud
{
    /// <summary>One scan of the visible Doubao desktop conversation.</summary>
    internal sealed class DoubaoObservation
    {
        public bool Found;
        public string ConversationId = "";
        public string Title = "";
        public bool Running;
        public bool Waiting;
        public string Detail = "";
        public string WaitingKey = "";
        public string StatusText = "";
    }

    /// <summary>
    /// Read-only Windows UI Automation adapter for the Doubao desktop app.
    /// Doubao's local databases are encrypted and it exposes no local state
    /// API, so the visible conversation's accessibility tree is the only
    /// observable source. Background conversations are not rendered and
    /// therefore cannot be observed with this adapter.
    /// </summary>
    internal static class DoubaoUia
    {
        private static readonly Regex MarkerPattern = new Regex(
            "待你确认|等待你确认|需要你确认|请确认|请求确认|等待批准|待批准|等待你回答|待你回答|需要你回答|请回答|请选择|等待你的选择|是否允许|是否继续|等待你操作",
            RegexOptions.Compiled);

        private static readonly Regex StrongMarkerPattern = new Regex(
            "^(待你确认|等待你确认|需要你确认|待你回答|等待你回答|需要你回答|等待你的选择|等待你操作|等待批准|待批准)",
            RegexOptions.Compiled);

        private static readonly Regex RunningTextPattern = new Regex(
            "^(正在[^，。！？：；,.!?:;]{0,10}|思考中|生成中|处理中|执行中|运行中|工作中|深度思考中|探索中)$",
            RegexOptions.Compiled);

        private static readonly Regex AllowButtonPattern = new Regex(
            "^(允许|同意|批准|确认执行|继续执行|确认|允许一次|始终允许|全部允许)$",
            RegexOptions.Compiled);

        private static readonly Regex DenyButtonPattern = new Regex(
            "^(拒绝|不同意|取消|不允许|拒绝并停止|全部拒绝)$",
            RegexOptions.Compiled);

        private static readonly Regex SubmitButtonPattern = new Regex(
            "^(提交|提交答案|回答|发送答案|发送|完成回答|跳过)$",
            RegexOptions.Compiled);

        private static readonly Regex StopButtonPattern = new Regex(
            "^(停止|停止生成|停止任务|停止运行|中止|停止回答)$",
            RegexOptions.Compiled);

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int count);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        /// <summary>
        /// Prefer the separate Doubao Work app ("DoubaoWork.exe"), then fall
        /// back to the legacy Doubao desktop app. Among a process's windows,
        /// prefer the visible, non-minimized, largest one (the main chat
        /// window) so tiny helper windows and browser popups are ignored.
        /// </summary>
        private static IntPtr FindDoubaoWindow()
        {
            IntPtr target = IntPtr.Zero;
            var bestPriority = 99;
            var bestArea = -1;
            var bestIconic = true;
            EnumWindows((hWnd, lParam) =>
            {
                if (!IsWindowVisible(hWnd)) return true;
                uint pid;
                GetWindowThreadProcessId(hWnd, out pid);
                string processName;
                try
                {
                    processName = System.Diagnostics.Process.GetProcessById((int)pid).ProcessName;
                }
                catch
                {
                    return true;
                }
                int priority;
                if (processName.IndexOf("DoubaoWork", StringComparison.OrdinalIgnoreCase) >= 0) priority = 0;
                else if (processName.IndexOf("Doubao", StringComparison.OrdinalIgnoreCase) >= 0) priority = 1;
                else return true;

                var buffer = new StringBuilder(512);
                GetWindowText(hWnd, buffer, buffer.Capacity);
                var title = buffer.ToString();
                if (title.Length == 0) return true;
                if (title.IndexOf("豆包", StringComparison.Ordinal) < 0 && title.IndexOf("Doubao", StringComparison.OrdinalIgnoreCase) < 0) return true;
                // Doubao Work also opens separate browser/authorization windows
                // ("… - 豆包工作浏览器"); they are not the task conversation.
                if (priority == 0 && (title.IndexOf("豆包工作浏览器", StringComparison.Ordinal) >= 0
                    || title.IndexOf("oauth", StringComparison.OrdinalIgnoreCase) >= 0
                    || title.Length > 200))
                    return true;

                RECT rect;
                GetWindowRect(hWnd, out rect);
                var area = Math.Max(0, rect.Right - rect.Left) * Math.Max(0, rect.Bottom - rect.Top);
                if (area < 300 * 300) return true;
                var iconic = IsIconic(hWnd);
                var better = target == IntPtr.Zero
                    || priority < bestPriority
                    || (priority == bestPriority && bestIconic && !iconic)
                    || (priority == bestPriority && iconic == bestIconic && area > bestArea);
                if (!better) return true;
                target = hWnd;
                bestPriority = priority;
                bestArea = area;
                bestIconic = iconic;
                return true;
            }, IntPtr.Zero);
            return target;
        }

        private static string CleanWindowTitle(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            var result = value.Trim();
            string[] suffixes = { " - 豆包工作浏览器", " - 豆包工作", " - 豆包", " - Doubao", "— 豆包" };
            foreach (var suffix in suffixes)
            {
                if (result.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                {
                    result = result.Substring(0, result.Length - suffix.Length).Trim();
                    break;
                }
            }
            if (result.Length > 60) result = result.Substring(0, 59) + "…";
            return result;
        }

        private static string CleanConversationTitle(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            var result = value.Trim();
            string[] suffixes = { " 归档对话", " 取消置顶", " 更多", " 置顶", " 归档" };
            bool changed = true;
            while (changed)
            {
                changed = false;
                foreach (var suffix in suffixes)
                {
                    if (result.EndsWith(suffix, StringComparison.Ordinal))
                    {
                        result = result.Substring(0, result.Length - suffix.Length).TrimEnd();
                        changed = true;
                        break;
                    }
                }
            }
            return result;
        }

        private static bool IsRunningStatus(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            var value = text.Trim();
            if (value.Length == 0 || value.Length > 16) return false;
            return RunningTextPattern.IsMatch(value);
        }

        private static string FindWaitingMarker(List<string> texts)
        {
            foreach (var raw in texts)
            {
                if (string.IsNullOrEmpty(raw)) continue;
                var value = raw.Trim();
                if (value.Length == 0 || value.Length > 80) continue;
                if (!MarkerPattern.IsMatch(value)) continue;
                // Chat paragraphs that merely mention confirmation are usually long.
                if (value.Length > 40 && (value.IndexOf('。') >= 0 || value.IndexOf('\n') >= 0)) continue;
                return value;
            }
            return "";
        }

        /// <summary>Scan the visible Doubao window once. Never throws.</summary>
        public static DoubaoObservation Scan()
        {
            var observation = new DoubaoObservation();
            try
            {
                var hwnd = FindDoubaoWindow();
                if (hwnd == IntPtr.Zero) return observation;
                var root = AutomationElement.FromHandle(hwnd);
                if (root == null) return observation;
                observation.Found = true;
                var windowTitle = CleanWindowTitle(root.Current.Name);

                string activeId = null;
                string activeTitle = null;
                var texts = new List<string>();
                var buttons = new List<string>();

                var all = root.FindAll(TreeScope.Descendants, Condition.TrueCondition);
                foreach (AutomationElement element in all)
                {
                    try
                    {
                        var name = element.Current.Name ?? "";
                        var aid = element.Current.AutomationId ?? "";
                        var cls = element.Current.ClassName ?? "";
                        var type = element.Current.ControlType.ProgrammaticName ?? "";
                        if (type == "ControlType.Text" && name.Length > 0) texts.Add(name);
                        else if (type == "ControlType.Button" && name.Length > 0) buttons.Add(name);
                        if (activeId == null && aid.StartsWith("conversation_", StringComparison.Ordinal) && cls.IndexOf("e2e-test-active", StringComparison.Ordinal) >= 0)
                        {
                            activeId = aid;
                            activeTitle = CleanConversationTitle(name);
                        }
                    }
                    catch
                    {
                        /* element went away while walking the tree */
                    }
                }

                observation.ConversationId = activeId ?? ("title:" + windowTitle);
                observation.Title = string.IsNullOrEmpty(activeTitle) ? windowTitle : activeTitle;

                var marker = FindWaitingMarker(texts);
                var hasAllow = false;
                var hasDeny = false;
                var hasSubmit = false;
                var hasStop = false;
                foreach (var raw in buttons)
                {
                    var button = raw.Trim();
                    if (button.Length == 0) continue;
                    if (AllowButtonPattern.IsMatch(button)) hasAllow = true;
                    if (DenyButtonPattern.IsMatch(button)) hasDeny = true;
                    if (SubmitButtonPattern.IsMatch(button)) hasSubmit = true;
                    if (StopButtonPattern.IsMatch(button)) hasStop = true;
                }

                foreach (var raw in texts)
                {
                    if (!IsRunningStatus(raw)) continue;
                    observation.Running = true;
                    observation.StatusText = raw.Trim();
                    break;
                }
                if (hasStop)
                {
                    observation.Running = true;
                    if (observation.StatusText.Length == 0) observation.StatusText = "正在工作中";
                }

                var waiting = false;
                var waitingKind = "confirm";
                var waitingDetail = "";
                if (hasAllow && hasDeny)
                {
                    waiting = true;
                    waitingKind = "confirm";
                    waitingDetail = marker.Length > 0 ? marker : "豆包需要你确认";
                }
                else if (hasSubmit && (marker.Length > 0 || buttons.Contains("跳过")))
                {
                    waiting = true;
                    waitingKind = "answer";
                    waitingDetail = marker.Length > 0 ? marker : "豆包需要你回答";
                }
                else if (marker.Length > 0 && StrongMarkerPattern.IsMatch(marker) && !hasStop)
                {
                    waiting = true;
                    waitingKind = Regex.IsMatch(marker, "回答|选择") ? "answer" : "confirm";
                    waitingDetail = marker;
                }

                if (waiting)
                {
                    observation.Waiting = true;
                    observation.Detail = (waitingKind == "answer" ? "待你回答：" : "待你确认：") + waitingDetail;
                    observation.WaitingKey = observation.ConversationId + ":wait:" + waitingKind + ":" + waitingDetail;
                }
                else if (observation.Running)
                {
                    observation.Detail = observation.StatusText;
                }

                if (string.IsNullOrEmpty(observation.Detail) && observation.Running) observation.Detail = "正在工作中";
            }
            catch
            {
                /* UIA can fail transiently while the app is busy */
            }
            return observation;
        }

        /// <summary>
        /// Try to bring the Doubao window and the requested conversation to
        /// the front. Used when a Doubao row is clicked.
        /// </summary>
        public static void ActivateConversation(string conversationId)
        {
            try
            {
                var hwnd = FindDoubaoWindow();
                if (hwnd == IntPtr.Zero) return;
                var root = AutomationElement.FromHandle(hwnd);
                if (root != null && !string.IsNullOrEmpty(conversationId) && conversationId.StartsWith("conversation_", StringComparison.Ordinal))
                {
                    try
                    {
                        var condition = new PropertyCondition(AutomationElement.AutomationIdProperty, conversationId);
                        var item = root.FindFirst(TreeScope.Descendants, condition);
                        if (item != null)
                        {
                            object pattern;
                            if (item.TryGetCurrentPattern(InvokePattern.Pattern, out pattern))
                            {
                                ((InvokePattern)pattern).Invoke();
                            }
                            else if (item.TryGetCurrentPattern(SelectionItemPattern.Pattern, out pattern))
                            {
                                ((SelectionItemPattern)pattern).Select();
                            }
                        }
                    }
                    catch
                    {
                        /* switching is best effort */
                    }
                }
            }
            catch
            {
                /* best effort */
            }
        }
    }
}
