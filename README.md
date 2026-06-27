# Coding Timer

一个用于记录 coding 时间、提醒休息的 Windows 桌面计时器。

## 功能

- 记录当前 coding 计时
- 连续 coding 达到设定时长后提醒休息
- 支持自动保存，减少异常退出或蓝屏导致的记录丢失
- 支持恢复未结束的计时
- 支持按前台软件和输入活动判断是否计入 coding 时间
- 支持查看历史时长统计
- 支持最小化到托盘运行

## 运行

### 直接使用

在 GitHub Releases 中下载 `CodingTimer.exe`，双击即可运行。

### 本地开发

```powershell
dotnet run --project CodingTimer.csproj
```

## 构建发布

```powershell
dotnet publish CodingTimer.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true
```

## 数据位置

程序运行后会把数据保存到当前用户本地数据目录，包含：

- 设置
- 当日统计
- 历史时长
- 未结束计时的恢复信息

## 项目说明

这是一个 WPF 桌面应用，适合需要专注计时、休息提醒和简单时长回顾的个人 coding 使用场景。
