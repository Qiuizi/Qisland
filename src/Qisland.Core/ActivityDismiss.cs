namespace Qisland.Core;

public static class ActivityDismiss
{
    public static bool IsLoginNotice(string id) =>
        id is "ykt:expired" or "ykt:expired-note" or "xxt:expired" or "xxt:expired-note";

    public static bool OnClick(ActivityKind kind, string dispatch, string id, bool sticky = false)
    {
        if (kind == ActivityKind.WaitingApproval || IsLoginNotice(id)) return false;
        if (dispatch is "otp" or "call" or "meeting" or "media" || id is "call" or "timer:focus") return false;
        if (dispatch == "update" && sticky) return false;
        // 内部的运行中状态（Agent、下载等）持续显示。普通外部推送仍可收起。
        return kind != ActivityKind.Running || dispatch == ExternalActivity.PushDispatch;
    }
}
