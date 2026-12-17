# 名言组件：内容来源改为 Hitokoto（一言）

改动：名言组件没有自定义 `quotes` 时，从 `https://v1.hitokoto.cn/?encode=json` 取一条句子。接口文档：[语句接口](https://developer.hitokoto.cn/sentence/)。

## 行为

- `quotes` 非空：仍然按原来的方式轮换自定义名言，不联网。
- `quotes` 为空：首次展示时请求一言；之后每 `Change every (minutes)`（默认 30 分钟）换一条；点一下立即换下一条。按秒桶轮换不再用于一言，改为按上次成功取词的时间计时。
- 点按最多每 1.2 秒发一次请求；同一面板上的多个名言组件共享一次在途请求，避免同时打到接口。
- 成功的结果存在手机的 `localStorage`（`nc:hitokoto`）。断网或接口失败时保留上一次结果，60 秒后重试；从未成功过时回退到内置的 22 条英文名言。
- 作者取 `from_who`，没有时取 `from`，显示为 `— 作者`。
- 请求只带正常的浏览器信息，不发送歌名、设备、用户等信息。

## 关于用户令牌

没有使用用户令牌，也没有把它写进仓库、应用配置或手机端：

- 语句接口文档没有 token 参数，也不要求登录；接口限制是每个客户端 2 次/秒。
- 这个 40 位的用户令牌属于**核心接口**（`https://hitokoto.cn/api/restful/v1`，用于账号信息、提交、点赞等），不是语句接口的凭据。
- 如果以后要做「从我赞过的句子里随机」，那是核心接口的功能，需要单独接，并按密钥管理处理。

## 改动的文件

| 文件 | 变化 |
|---|---|
| `android/app/src/main/assets/www/widgets/time.js` | `W.quote` 在 `quotes` 为空时请求一言，失败回退；抽出共享请求与本地缓存 |
| `tools/ui-tests/quote.spec.js` | 新增。一言取词、点按换句、自定义覆盖、缓存保留、离线回退 |
| `PRIVACY.md` | 网络表增加 `v1.hitokoto.cn` 一行 |

## 测试

```bash
cd tools/ui-tests
npx playwright test quote.spec.js
```

## 手机端部署注意

名言组件是手机面板的前端代码，打包在 Android APK 的 `assets/www` 里。只重新编译并运行电脑端 Agent 只能更新**电脑上的实时预览**和浏览器面板 `/panel/`，手机上的名言组件不会变；要让手机生效必须重新构建并安装手机端 APK。

本地构建默认用 debug 签名，和官方版的签名不同，Android 不允许直接覆盖安装。可选做法：

1. 卸载官方版后安装自建版（会清空手机端本地数据，包括配对信息，需要重新配对）；
2. 使用和官方版相同的签名密钥构建；
3. 如果只是想先在电脑上看效果，重新编译 Agent 后打开设置页的「实时预览」或浏览器面板 `/panel/` 即可。

本次本机验证采用第 1 种：`android/` 下 `./gradlew assembleRelease`（没有官方签名配置时回落 debug 签名），备份并卸载官方版，再安装 `app/build/outputs/apk/release/app-release.apk`。安装后设备 ID 会因签名变化而改变，USB 连接会自动恢复配对；手机端的计时器、清单、通知/麦克风等权限需要重新设置和授权。

小米手机可能用 `INSTALL_FAILED_USER_RESTRICTED: Install canceled by user` 拦截 `adb install`。可以在手机的安装器里走右上角「⋮ → 单次安装授权」，或在开发者选项里打开「USB 安装」和「USB 调试（安全设置）」。之后在同一台电脑上用同一 debug 密钥构建的 APK 可以覆盖升级；官方签名的更新不能直接覆盖这个自建版。
