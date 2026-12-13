# Revit 2024 简体中文族库

[Autodesk 官方内容下载页](https://www.autodesk.com/support/technical/article/caas/tsarticles/ts/2BQRb68xV4vUxhiNWfnv7k.html) · [本地检测与接入脚本](Connect-ChineseLibrary.ps1)

使用本地族库检索或按族文件放置构件时，需要能访问相应 RFA。读取现有项目、核对构件或调用已载入的类型，无需预装整套族库。

1. 在官方页面找到 **Chinese Content v1 for Revit 2024**（`RVTCPCHS.exe`）。核对 Autodesk 数字签名并按官方说明安装。Chinese_INTL 是另一套内容。
2. 在脚本目录打开 PowerShell 7，运行下方第一条命令。脚本只在本地统计 RFA 数量，Active 表示当前配置路径。默认目录有时只有少量样例，数量不能证明版本或完整性。
3. 如果要切换，确认所选路径后运行第二条命令。插件已指向正确目录时可以跳过。重启 Revit 2024，在侧栏工具页重建索引并搜索一个已知的族。

```powershell
./Connect-ChineseLibrary.ps1
./Connect-ChineseLibrary.ps1 -LibraryRoot 'D:\Libraries\Chinese' -Apply
```

脚本不会上传族文件、下载或执行外部安装程序。只有显式指定目录并传入 `-Apply` 才写入当前用户的插件配置，已有配置会保留备份。环境变量 `BIMBATCH2024_LIBRARY_ROOT` 优先。也可在安装插件时直接使用 `./Install.ps1 -LibraryRoot 'D:\Libraries\Chinese'`。

族文件依照各自许可使用。此仓库的 Apache-2.0 许可仅适用于项目自有代码。
