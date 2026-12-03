# 插件市场离线快照

本目录保存随 Qisland 客户端打包的官方签名索引与撤销名单快照（由独立插件仓 `Qiuizi/qisland-plugins` 同步而来），用于：

1. 独立克隆 `Qisland` 主程序仓时直接编译（无需额外拉取 `qisland-plugins`）；
2. 用户断网或初次启动时的离线市场展示与撤销名单校验。

线上分发内容（官方与社区插件、主题、样例包、投稿表单、审核与签名发布工作流）唯一维护源在独立仓库 `Qiuizi/qisland-plugins`。
主程序仓与插件仓同步 / 校验脚本见 `scripts/sync-plugin-snapshot.ps1`。
