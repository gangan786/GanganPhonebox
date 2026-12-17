# 歌词源改造：网易云优先，LRCLIB 兜底

改动目标：手机端「同步歌词」组件取词时，先问网易云音乐，拿到可用结果就不再问 LRCLIB；拿不到才降级到原来的 LRCLIB 路径。

## 改了哪些文件

| 文件 | 变化 |
|---|---|
| `agent/PhoneBox.Agent/NetEaseLyrics.cs` | 新增。网易云公开接口客户端：搜索 → 匹配打分 → 取 LRC → 清洗 |
| `agent/PhoneBox.Agent/LyricsService.cs` | `LookUp` 里插入网易云分支（在 LRCLIB 退避检查之前），构造函数接收注入的 `NetEaseLyrics` |
| `agent/PhoneBox.Agent/Program.cs` | 注册时注入 `NetEaseLyrics`；`PHONEBOX_LYRICS_NETEASE=0` 可关闭 |
| `agent/PhoneBox.Agent.Tests/NetEaseLyricsTests.cs` | 新增。匹配打分、制作信息过滤、纯音乐识别、归一化 |

## 取词流程

```
手机 GET /api/lyrics?widget=home/lyrics
  └─ LyricsService.ForAsync   ← 先校验该 widget 自己的「Look up lyrics」开关
       └─ LookUp
            ├─ NetEaseLyrics.TryAsync
            │    ├─ /api/search/get/web?s=标题 艺人&type=1&limit=20
            │    ├─ 打分：同名 100 / 近似 45，同艺人 60 / 近似 25，专辑相同 +30 / 近似 +15，
            │    │        时长差 ≤2s +40、≤5s +20、≤20s +5、>20s −120，
            │    │        命中「原唱/翻唱/伴奏/DJ版…」−80；低于 60 判未命中
            │    ├─ /api/song/lyric?id=…&lv=-1&kv=-1&tv=-1
            │    ├─ 纯音乐标记 → 直接返回 instrumental（不降级）
            │    ├─ 去掉作词/作曲/编曲/制作人…等制作信息行
            │    └─ 命中 → 缓存 6 小时
            └─ 未命中 → 原有 LRCLIB 流程（退避、缓存、Retry-After 都保留）
```

## 验证结果

同一台机器、同一首歌（`Ethereal — Little End`，纯音乐）：

| 版本 | `/api/lyrics` 返回 |
|---|---|
| 官方 0.11.6 | `{"status":"notfound"}` |
| 改造版 | `{"status":"ok","instrumental":true}` |

另一首纯音乐 `All Smiles — Isaac Shepard`：网易云精确命中同一曲目；LRCLIB 会匹配到同名的 `All Smiles — Sworn In`，给出 66 行别人的歌词——这类误配在改造后被挡住了。

续测时遇到同一首歌的独唱版/合唱版同名同主唱（播放器只报「雪 — 杜婧荧」，专辑《孤独的乐章》，226 s；网易云首条却是 231 s、专辑《雪》的独唱版）。评分加入「专辑一致 +30 / 近似 +15」后选中 226 s 的合唱版，单测覆盖了这一例。

单元测试：`dotnet test --filter "FullyQualifiedName~NetEaseLyricsTests|FullyQualifiedName~LyricsServiceTests"` → 62 passed。

## 构建与安装

```bash
bash scripts/with-netease/rebuild-and-install.sh   # 编译 → 停服 → 备份 → 替换 → 启动 → 自检
bash scripts/with-netease/restore-official.sh      # 还原官方版本（有备份则直接换回）
```

需要 .NET 10 SDK（`~/.dotnet`）与 Xcode Command Line Tools（编译 `MacMedia.m`）。

两个脚本的约定：

- 第一次替换时，官方 0.11.6 的原安装备份到 `~/Library/Application Support/PhoneBox/app.before-netease`（只备份一次，之后重跑不会覆盖）。
- `restore-official.sh` 只接受官方签名（`Identifier=net.oxog.phonebox.agent`）的备份；找不到时会重新安装官方版本。因此不会把改造版误当官方版换回来。
- 备份若沿用旧名 `app.official-<版本>`，脚本也会识别并接管。

## 注意

- **官方自动更新会覆盖**：版本号仍是 0.11.6，`Settings › Updates` 里一旦升级到新版本，替换的就是官方二进制，需要重跑 `rebuild-and-install.sh`。
- **接口是非官方的**：`music.163.com/api/*` 没有文档、可能加风控。请求带了 `Referer` 与浏览器 UA；失败只降级、不计入 LRCLIB 的失败退避。
- **隐私**：开启歌词查询的组件会让电脑（不是手机）访问 `music.163.com`，只发送标题/艺人/专辑/时长。不需要时把组件的「Look up lyrics」关掉，或设 `PHONEBOX_LYRICS_NETEASE=0`。
- **只覆盖电脑端播放的歌**：手机自己播放的歌仍然没有歌词，这一限制来自上游 `lyricKeyOf` 的 `!m.phone` 判断，本次未改。
- **只做逐行同步**：网易云的逐字时间轴（YRC）接口没接，需要的话可以再加。
