using System.Windows;
using System.Windows.Controls;
using Qisland.Core;

namespace Qisland.App;

public sealed partial class SettingsWindow
{
    private string _wbTimeMsg = "";
    private bool _wbTimeBad;
    private string _wbBindMsg = "";
    private bool _wbBindBad;

    private void WorkBuddyCheckinSection(StackPanel p)
    {
        var svc = _app.WorkBuddyService;
        p.Children.Add(Section("WorkBuddy 每日签到"));
        var inner = new StackPanel();
        if (svc == null)
        {
            inner.Children.Add(Note("签到服务还没启动"));
            p.Children.Add(Card(inner));
            return;
        }

        RefreshOn("接入其他软件", h => svc.Changed += h, h => svc.Changed -= h);

        var on = Features.On(Features.WorkBuddyCheckin);
        var autoEnabled = svc.AutoClaimEnabled;
        var silentMode = svc.SilentMode;
        var bindInfo = svc.BindingInfo;

        inner.Children.Add(DialogKit.Row(
            "签到方式",
            silentMode ? "静默后台（国内账号 OAuth，不打开 WorkBuddy，失败不回退 OCR）" : "桌面窗口（读取 WorkBuddy 窗口中的「Buddy 加油站」卡片）",
            DialogKit.Segmented(["桌面窗口", "静默后台"], silentMode ? 1 : 0, idx =>
            {
                svc.SetSilentMode(idx == 1);
                Render();
            })));

        inner.Children.Add(DialogKit.Row(
            "每日状态检查",
            silentMode
                ? "到点后后台静默查询「Buddy 加油站」状态（无需打开 WorkBuddy，不等待空闲或全屏）。"
                : "到点后在电脑空闲时检查「Buddy 加油站」。",
            DialogKit.Switch(on, v =>
            {
                Features.Set(Features.WorkBuddyCheckin, v);
                Render();
            })));
        if (on)
            inner.Children.Add(DialogKit.Row(
                "自动领取积分",
                silentMode
                    ? "到点后台静默领取当日积分（仅使用本机 DPAPI 加密的国内账号凭据）。"
                    : "打开 WorkBuddy，为当前登录的账号点击当天的领取按钮。",
                DialogKit.Switch(autoEnabled, v =>
                {
                    Features.Set(Features.WorkBuddyAutoClaim, v);
                    Render();
                })));

        if (silentMode)
        {
            var bindBtns = new StackPanel { Orientation = Orientation.Horizontal };
            string bindDesc;
            var bindWarning = false;

            if (svc.BindingInProgress)
            {
                bindDesc = string.IsNullOrWhiteSpace(svc.BindStatus)
                    ? "已在浏览器打开腾讯登录页，等待您完成授权…"
                    : svc.BindStatus;
                bindBtns.Children.Add(DialogKit.Button("取消授权", () =>
                {
                    svc.CancelBind();
                    Render();
                }));
            }
            else if (bindInfo.IsBound)
            {
                if (bindInfo.IsExpired)
                {
                    bindWarning = true;
                    bindDesc = "授权已失效，请重新连接腾讯账号（不会回退 OCR）";
                }
                else
                {
                    var expText = bindInfo.ExpiresAtUtc is { } exp
                        ? $" · 有效至 {exp.ToLocalTime():yyyy-MM-dd HH:mm}"
                        : " · 按需自动续期";
                    bindDesc = $"已连接：{bindInfo.DisplayName}（{bindInfo.Domain}）{expText}";
                }

                bindBtns.Children.Add(DialogKit.Button(
                    bindInfo.IsExpired ? "重新连接" : "重新绑定",
                    async () =>
                    {
                        _wbBindMsg = "";
                        _wbBindBad = false;
                        var (ok, msg) = await svc.StartBindAsync();
                        _wbBindBad = !ok;
                        _wbBindMsg = msg;
                        if (IsLoaded) Render();
                    },
                    primary: bindInfo.IsExpired));

                bindBtns.Children.Add(DialogKit.Button("断开", () =>
                {
                    _wbBindBad = !svc.DisconnectSilentAccount(out _wbBindMsg);
                    Render();
                }, danger: true));
            }
            else
            {
                bindDesc = string.IsNullOrWhiteSpace(bindInfo.StatusMessage)
                    ? "未绑定国内个人账号；点击后仅在浏览器打开腾讯登录页完成授权。"
                    : bindInfo.StatusMessage;
                bindBtns.Children.Add(DialogKit.Button("绑定腾讯账号", async () =>
                {
                    _wbBindMsg = "";
                    _wbBindBad = false;
                    var (ok, msg) = await svc.StartBindAsync();
                    _wbBindBad = !ok;
                    _wbBindMsg = msg;
                    if (IsLoaded) Render();
                }, primary: true));
            }

            var bindRow = DialogKit.Row("腾讯账号绑定", bindDesc, bindBtns);
            if (bindWarning && bindRow.Children[0] is StackPanel left && left.Children.Count > 1 && left.Children[1] is TextBlock descBlock)
                descBlock.Foreground = DialogKit.Danger;
            inner.Children.Add(bindRow);

            if (_wbBindMsg.Length > 0)
            {
                var bMsg = DialogKit.Text(_wbBindMsg, 11.5, FontWeights.SemiBold, _wbBindBad ? DialogKit.Danger : Theme.Green);
                bMsg.Margin = new Thickness(0, 0, 0, 8);
                inner.Children.Add(bMsg);
            }
        }

        var timeBox = DialogKit.Box(svc.Config.Serialize(), 76);
        var timeRow = new StackPanel { Orientation = Orientation.Horizontal };
        timeRow.Children.Add(timeBox);
        timeRow.Children.Add(DialogKit.Button("保存", () =>
        {
            _wbTimeBad = !svc.SetTime(timeBox.Text, out _wbTimeMsg);
            Render();
        }));
        inner.Children.Add(DialogKit.Row("每日计划时间", "北京时间 24 小时制（默认 09:00）", timeRow));
        if (_wbTimeMsg.Length > 0)
        {
            var msg = DialogKit.Text(_wbTimeMsg, 11.5, FontWeights.SemiBold, _wbTimeBad ? DialogKit.Danger : Theme.Green);
            msg.Margin = new Thickness(0, 0, 0, 8);
            inner.Children.Add(msg);
        }

        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        var canCheck = on && !svc.Running && (!silentMode || (bindInfo.IsBound && !svc.BindingInProgress));
        var checkBtn = DialogKit.Button(
            svc.Running ? "检查中…" : (autoEnabled ? "立即签到" : "检查状态"),
            () =>
            {
                svc.CheckNow();
                Render();
            },
            primary: silentMode ? (bindInfo.IsBound && !bindInfo.IsExpired) : autoEnabled);
        checkBtn.IsEnabled = canCheck;
        var openBtn = DialogKit.Button("打开 WorkBuddy", () =>
        {
            if (!svc.OpenClient())
            {
                _wbTimeBad = true;
                _wbTimeMsg = "本机未找到 WorkBuddy，请先安装或启动一次客户端";
                Render();
            }
        }, primary: !silentMode && !autoEnabled);

        if (silentMode)
        {
            actions.Children.Add(checkBtn);
            actions.Children.Add(openBtn);
        }
        else
        {
            actions.Children.Add(autoEnabled ? checkBtn : openBtn);
            actions.Children.Add(autoEnabled ? openBtn : checkBtn);
        }

        var resultDesc = silentMode
            ? $"{svc.StatusSummary}\n{svc.SourceSummary}"
            : svc.StatusSummary;
        inner.Children.Add(DialogKit.Row("最近结果", resultDesc, actions));

        inner.Children.Add(Note(silentMode
            ? "仅首次绑定或授权失效时打开腾讯登录页；其余日子由 Qisland 后台静默续期并签到，WorkBuddy 完全退出也可用，失败不回退 OCR。"
            : "请展开 WorkBuddy 左侧栏，以便读取「Buddy 加油站」轮播卡片。"));
        p.Children.Add(Card(inner));
    }
}
