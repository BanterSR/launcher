# Momoko 通行证登录与启动票据

所有客户端（PC 启动器、Android APK）用同一套流程进入游戏：

1. 在系统浏览器里授权登录 Momoko 通行证，客户端不接触通行证的账号、密码或任何登录方式。
2. 用**客户端应用 ID** 指明目标服务器，向 Momoko 申请一次性启动票据。
3. 用票据向这台游戏服务器的 SDK 换取游戏会话。

游戏服务器不是 OIDC 客户端，Momoko 不提供面向玩家的 OIDC 授权页。通行证与游戏之间只有使用权限：游戏账号由游戏服务器在通行证用户第一次用启动票据登录时自动建好（第 6、7 节）。游戏账号密码直接登录游戏服务器只存在于开发构建（第 8 节）。

在游戏自己的登录界面登录的游戏（如蓝色星原）在游戏请求登录时才走第 1–3 步，见第 9 节「PC 启动器」。

## 1. 通行证登录（浏览器授权）

通行证服务地址记作 `{momoko}`（Momoko 系统设置 · 常规的用户端对外地址，例如 `https://user.alsl.xyz`）。接口前缀 `/api/v1`，JSON 字段为 camelCase。

- 成功：`{"code":200,"message":"success","data":{...}}`
- 失败：HTTP 状态码同 `code`，`{"code":<status>,"message":"PASSPORT_*"}`

客户端只通过浏览器授权取得通行证会话。通行证网页支持的任何登录方式（密码、邮箱验证码、两步验证等）都在浏览器里完成，客户端不受登录方式变化影响。

### 1.1 授权流程

1. **发起：**`POST /api/v1/auth/client`，无需登录。
   - 请求：`{game, deviceId, device, serverId, verifyCode}`。
     - `game`：客户端所属的游戏（支持客户端启动的游戏 ID）；Momoko 启动器本身为空。不是这样的游戏时返回 400 `PASSPORT_INVALID_ARGUMENT`。
     - `serverId`：客户端已选好的服务器，须是 `game` 的服务器（`game` 为空时必须为空）；不存在或游戏不支持客户端启动时 400 `PASSPORT_SERVER_NOT_FOUND`。`game` 不为空而它为空时，玩家在授权页选服务器。
     - `verifyCode`：授权页是否显示 `userCode` 请玩家与客户端上显示的核对；客户端自己打开授权页、不显示代码（浏览器单点授权）时为 false。
     - `deviceId`：客户端首次运行生成并持久保存的随机 ID，同一设备只保留一个会话。
     - `device`：设备名，启动器为 `Momoko 启动器 (Windows)`，APK 为 `学马仕 Android`。
   - 返回：`{deviceCode, userCode, interval, expiresIn}`。
     - `deviceCode`：32 字节随机数的无填充 base64url，只给客户端，用于领取会话。
     - `userCode`：8 个字符，字母表 `BCDFGHJKLMNPQRSTVWXZ`，显示为 `XXXX-XXXX`。
     - `interval` 为 2（秒），`expiresIn` 为 600（秒）。
   - 同一 IP 发起过于频繁时返回 429 `PASSPORT_TOO_MANY_REQUESTS`。
2. **打开浏览器：**客户端用它所连的 Momoko 地址拼出授权页 `{momoko}/authorize?code=XXXX-XXXX`，在浏览器打开。`verifyCode` 为 true 的客户端在自己的界面上显示 `userCode`，提示玩家在浏览器里核对并授权；否则只提示在浏览器里授权。
3. **网页授权（`{momoko}/authorize`）：**
   - 没有登录时先走通行证网页的正常登录，登录后回到授权页。
   - 授权页（`GET /api/v1/auth/client/pending?userCode=`，返回 `{game, server, device, userCode, verifyCode, choices, createTime, expireTime}`）显示客户端（游戏名，启动器为“Momoko 启动器”）、客户端选好的服务器、设备名与发起时间，`verifyCode` 为 true 时显示 `userCode`，提供“授权”和“拒绝”。
   - 客户端声明了游戏而没选服务器时，`choices` 为这款游戏里玩家能玩的服务器，玩家选一台（只有一台能启动时默认选中，不能启动的显示“暂时无法启动”、不能选）。
   - 授权：`POST /api/v1/auth/client/approve {userCode, serverId}`（`serverId` 只在要玩家选服务器时用：须是这款游戏里玩家能用、能启动的服务器，否则 400 `PASSPORT_SERVER_NOT_FOUND`、`PASSPORT_LAUNCH_NO_ACCESS`、`PASSPORT_LAUNCH_BANNED` 或 `PASSPORT_GAME_UNAVAILABLE`）；拒绝：`POST /api/v1/auth/client/deny {userCode}`。两个接口都需要网页会话的 Bearer。
   - `userCode` 不存在、已过期或已处理：404 `PASSPORT_AUTH_NOT_FOUND`。
4. **领取：**客户端每隔 `interval` 秒调用 `POST /api/v1/auth/client/token {deviceCode}`，无需登录。

   | 状态 | message | 客户端处理 |
   | --- | --- | --- |
   | 200 | — | 返回 `{accessToken, refreshToken, expiresIn, serverId}`，为授权的通行证用户建立这台设备的会话（`deviceId`、`device`）；`serverId` 为客户端选好或玩家选的服务器（启动器本身为空）；`deviceCode` 作废 |
   | 400 | `PASSPORT_AUTH_PENDING` | 还没有授权，继续轮询 |
   | 400 | `PASSPORT_AUTH_SLOW_DOWN` | 轮询过快，间隔加 2 秒后继续 |
   | 400 | `PASSPORT_AUTH_DENIED` | 玩家拒绝，结束 |
   | 400 | `PASSPORT_AUTH_EXPIRED` | 已过期、已领取或不存在，结束 |

   客户端取消时停止轮询即可，授权请求到期后自然失效。

### 1.2 会话

| 接口 | 请求 | 返回 data |
| --- | --- | --- |
| `POST /api/v1/auth/refresh` | `{refreshToken}` | `{accessToken, refreshToken, expiresIn}`，访问令牌与刷新令牌一起轮换，旧令牌立即失效 |
| `POST /api/v1/auth/logout` | 需要 Bearer | 删除本设备会话 |
| `GET /api/v1/me` | 需要 Bearer | `PassportMe`（`id, username, name, avatar, ...`） |

- 客户端长期保存刷新令牌；访问令牌只放在内存里，有效期 `expiresIn` 秒，过期后调用刷新接口。
- 注册、找回密码、账号管理都在通行证网页完成：`{momoko}/register`、`{momoko}/forgot`、`{momoko}/account`。
- 通行证网页自身的登录接口（`/api/v1/auth/login` 等）只供网页使用，客户端不调用。

## 2. 客户端应用凭据

每台支持客户端启动的游戏服务器在 Momoko 中有一组客户端应用凭据：应用 ID 和应用密钥。

- **应用 ID（`appId`）：**公开标识，客户端靠它指明要登录哪台服务器。
  - 格式为 `app_` 加 16 个小写 base32 字符（10 字节随机数，RFC 4648 字母表转小写，无填充），全局唯一。
- **应用密钥（`appSecret`）：**Momoko 用它签发启动票据，游戏服务器用它验证票据确实来自 Momoko。
  - 格式为 32 字节随机数的无填充 base64url（43 个字符）。
  - Momoko 加密保存。
  - 只配置在游戏服务器上，不进入任何客户端。

**生成与重置**（管理员在服务器“连接设置 → 客户端”中操作）：

- **生成：**第一次生成时，同时得到应用 ID 和应用密钥。
- **重置密钥：**只换应用密钥。旧密钥立即失效，需要更新游戏服务器配置；已发布的 APK 不受影响。
- **重新生成应用 ID：**同时换应用 ID 和应用密钥。旧凭据立即失效，需要更新游戏服务器配置并重新打包 APK。
- 两种重置都要先确认。

**配置位置：**

| 位置 | 应用 ID | 应用密钥 |
| --- | --- | --- |
| Momoko | `game_servers.client_app_id` | 加密保存 |
| 游戏服务器配置 | `momoko.app_id` | `momoko.app_secret` |
| Android APK | 不内置，玩家在授权页选择服务器（第 1.1 节） | 无 |
| PC 启动器 | 不内置，从第 3 节的列表里取得，由玩家选择服务器 | 无 |

**可启动的条件：**服务器的游戏适配器支持客户端启动、已接入 MGP、已生成应用凭据，并且填写了 SDK 与游戏服务端地址。不满足的服务器对客户端来说不存在。

客户端地址指 `client_sdk_url`、`client_game_url`、`client_resource_url`：不带路径的 HTTP(S) origin，由管理员在“连接设置 → 客户端”中填写。资源服务器地址可以不填，客户端这时使用官方资源。

## 3. 查询启动目标（Momoko）

两个接口都需要 Bearer，按服务器给出，返回同一种结构 `PassportLaunchServer`：

```json
{
  "server": GameServerBrief,
  "endpoints": {"sdk": "https://...", "game": "https://...", "resource": "https://..."},
  "account": {"playerId": "…", "displayId": "…", "account": "…", "nickname": "…", "level": 1, "avatarAsset": "…"} | null,
  "access": "ok",
  "ready": true,
  "lastLaunchAt": "2026-12-03T12:00:00Z" | null
}
```

- **endpoints：**服务器的客户端地址。`resource` 为空时客户端使用官方资源。
- **server.appIcon、server.appBackground：**这台服务器的图标和背景（图片，背景也可以是视频，不限格式），管理员在 Momoko 服务器的「接入设置」里上传，文件放在 Momoko 配置的对象存储（系统设置 · 储存）里，这里是公开链接；没有上传时为空。Momoko 后台、通行证网页和启动器都只用这两个链接，换文件后链接随之改变。
- **account：**玩家在这台服务器上的游戏账号，由游戏服务器按通行证用户 id 给出；还没进过游戏、不能用或游戏服务器连不上时为 `null`。第一次申请票据登录时游戏服务器自动建号，客户端不需要也不能绑定或新建账号。
- **access：**通行证能不能用这台服务器：
  - `ok`：能用（服务器公开，或玩家接受过这台服务器的邀请）；
  - `no_access`：服务器仅邀请，玩家还没有接受过邀请。客户端引导玩家用浏览器打开通行证的 `{momoko}/invite` 输入邀请码，接受后刷新；
  - `banned`：通行证被禁止使用这台服务器（管理员在 Momoko 的通行证页面或 GM 玩家页封禁）。`ban` 给出截止时间 `until`（为空是永久）与原因 `reason`，客户端照着显示，不能开始游戏。
- **ready：**服务器现在能不能启动；为 false 时客户端只提示“暂时无法启动”，不显示原因。

  封禁只在 Momoko：被封禁的通行证拿不到启动票据与 Hook 包；封禁时正在玩的，Momoko 让游戏服务器踢下线（游戏作废他的登录凭据），之后要重新申请票据。游戏服务器没有账号封禁。
- **lastLaunchAt：**最近一次从客户端申请启动票据的时间。

### `GET /api/v1/launch/servers`

返回 `{"servers": [PassportLaunchServer]}`，供 PC 启动器使用。

- **列出：**玩家有权限的服务器（和通行证「我的游戏」一样），游戏要支持客户端启动；服务器没准备好时照样列出，`ready` 为 false。
- **排序：**玩过的在前，按最近使用倒序；其余按服务器名称排序。

### `GET /api/v1/launch/servers/{serverId}`

返回这一台的 `PassportLaunchServer`，供单服务器客户端使用。

- 玩家不能用时照常返回，`access` 为 `no_access` 或 `banned`。
- 服务器不存在，或游戏不支持客户端启动：400 `PASSPORT_SERVER_NOT_FOUND`。

## 4. 游戏账号

没有「绑定已有账号」「新建账号」接口。游戏账号归游戏服务器管：通行证用户第一次用启动票据登录时，游戏服务器按票据里的通行证用户 id 新建账号并记住这个 id，之后每次登录都是这个账号；玩家不能用了，账号和数据也保留，再能用时还是这个账号。

## 5. 启动票据（Momoko 签发）

`POST /api/v1/launch/servers/{serverId}/ticket`，请求体为 `{}`，需要 Bearer。

- **返回：**`{ticket, expiresIn}`，`expiresIn` 为 120。签发成功后记一次启动。票据里没有游戏账号，签发时还不知道（第一次登录时游戏服务器才建号）。
- **错误：**

  | 状态 | 错误码 | 原因 |
  | --- | --- | --- |
  | 400 | `PASSPORT_SERVER_NOT_FOUND` | 服务器不存在或游戏不支持客户端启动 |
  | 400 | `PASSPORT_LAUNCH_NO_ACCESS` | 这台服务器要接受邀请才能玩 |
  | 400 | `PASSPORT_LAUNCH_BANNED` | 通行证被禁止使用这台服务器 |
  | 400 | `PASSPORT_GAME_UNAVAILABLE` | 服务器暂时无法启动（没准备好或应用密钥不可用） |

票据格式：

```
ticket  = "lt2." + b64url(payload) + "." + b64url(HMAC-SHA256(key, "momoko-launch-ticket.v2." + b64url(payload)))
payload = {"aid":<appId>,"sid":<服务器 id>,"uid":<通行证用户 id>,"jti":<16 字节随机数的 b64url>,"iat":<Unix 秒>,"exp":<iat+120>}
```

- `b64url` 为无填充的 base64url。
- payload 为紧凑 JSON，字段按上面的顺序排列。
- `aid`、`sid`、`uid`、`jti` 都是字符串，`iat`、`exp` 是整数。
- `key` 为该服务器应用密钥字符串的 UTF-8 字节。MGP 密钥只用于 MGP 管理通道和客户端日志凭证，不参与启动票据。

## 6. 票据登录（游戏服务器 SDK）

`POST /passport/ticket-login`，请求体为 `{"ticket":"lt2...."}`。

游戏服务器配置应用 ID（`momoko.app_id`）和应用密钥（`momoko.app_secret`），缺任一项不能启动。

**校验顺序：**

1. 格式与前缀。
2. `aid` 等于本服 `momoko.app_id`。
3. HMAC 用本服 `momoko.app_secret` 计算，常量时间比较。
4. 时间：`iat ≤ now+60`，`exp > now`，`exp − iat ≤ 300`。
5. `jti` 只能用一次，内存记录保留到 `exp`。

通过后找到票据里通行证用户 `uid` 的账号（第一次登录时新建），签发游戏会话，返回内容按游戏：

| 游戏 | 返回 |
| --- | --- |
| gakumas | `{"idToken","platformToken","refreshToken","userId","expiresIn","playerId","publicUserId"}`，与其他登录方式走同一个开会话流程 |
| azurpromilia | `{"openId","token","playerId","expiresIn"}`，`token` 为游戏令牌（网关登录校验 openId 与它） |

| 状态 | message | 含义 |
| --- | --- | --- |
| 400 | `invalid request` | 请求体无效 |
| 401 | `INVALID_TICKET` | 格式、签名、时间或 `aid` 不符，或票据已用过 |

gakumas 后续刷新照旧使用 `/securetoken/v1/token`。

## 7. 游戏内账号引继

游戏内原有的“数据引继”（Bandai Namco ID 连携）在本系统里表示“这个游戏账号属于 Momoko 通行证用户”。游戏内不输入任何账号密码，也不在游戏内切换账号。

- **连携状态：**通行证用户第一次票据登录时，游戏服务器新建的账号带着 `uid` 为主体的 Bandai Namco ID 连携（gakumas；azurpromilia 记在账号的 `passport_uid`），之后不变。游戏内因此显示为“已连携”。
- **连携页（`/bnid/login.html`，正式构建）：**说明游戏账号由 Momoko 通行证管理，提供打开通行证账号页 `{momoko}/account` 的按钮和返回按钮。返回按钮回到客户端的 `backto`。这个页面不签发引继码。
- **游戏内解除连携、引继码迁移：**正式构建一律拒绝。换一个通行证用启动器或 APK 的退出登录。

## 8. 开发构建：游戏账号密码直接登录

游戏服务器 SDK 中直接用游戏账号密码注册或登录的入口只在开发构建里编译（gakumas：`go build -tags dev`），用于调试时跳过 Momoko。正式构建没有这些入口。

gakumas 开发构建的入口：

- `POST /account/register`
- `POST /account/login`
- `/bnid/login.html`：开发构建中是用 SDK 账号密码签发引继码的表单，替换第 7 节的正式页面

azurpromilia 开发构建（`go build -tags dev`）提供 PC SDK 弹窗的邮箱注册、账号密码登录（`/passport/client/user/*`、`/player/client/channel/login`）；正式构建这些路径回“僅支援 Momoko 通行證登入”。

PC 启动器开发版的“账号密码（测试）”登录方式调用 `POST /account/login`，只能用于开发构建的游戏服务器。用户版启动器和 APK 没有这个入口。

## 9. 客户端流程

### 共同部分

1. **读取保存的登录：**没有保存的通行证刷新令牌时，显示通行证登录。
2. **登录：**按第 1.1 节在浏览器里授权，领取会话后保存刷新令牌：启动器存 Windows 凭据管理器，APK 用 AndroidKeyStore 加密保存。
3. **退出登录：**调用 `POST /auth/logout`，并删除保存的刷新令牌。

### PC 启动器

1. 调用 `GET /launch/servers`，左侧列出所有服务器，玩家选择一台。
2. 没有能用的服务器，或选中目标 `access` 不是 `ok` 时，提供「输入邀请码」，用浏览器打开 `{momoko}/invite`。
3. 每个游戏的启动组件：用访问令牌取这台服务器所属游戏现在的 Windows Hook 包（`/launch/servers/{serverId}/hooks/windows`，见 Momoko 的 docs/client-hook.md），解密后照它启动游戏。
4. 启动器登录的游戏：开始游戏时调用 `/launch/servers/{serverId}/ticket`，再调用 `POST {endpoints.sdk}/passport/ticket-login`，回包原样交给启动组件，启动器不解读。
5. 游戏内登录的游戏：开始游戏时不取票据。游戏请求登录时，启动器照官方 SDK 跳到浏览器单点授权：按第 1.1 节另发起一次授权（`game` 为这个游戏，`serverId` 为启动器里选的服务器，`verifyCode=false`：授权页由启动器直接打开，不显示、不核对 `userCode`；设备 ID `<设备 ID>-<游戏>`，与启动器自己的会话分开）。授权得到的会话按 Momoko 地址与游戏保存刷新令牌，之后在有效期内直接刷新使用，不再打开浏览器，刷新被拒（401）时才重新授权；启动器退出通行证登录时一并删除。用这个会话调用 `/launch/servers/{serverId}/ticket`，再调用 `POST {endpoints.sdk}/passport/ticket-login`，回包交给游戏。
6. 游戏要打开 Momoko 的页面（如付款页，游戏服务端下单时 Momoko 回的 `payUrl`）时由启动器打开，只打开与通行证同源的地址；付款在 Momoko 通行证网页完成，不经启动器的通行证会话。

### Android APK

APK 只内置 Momoko 地址与游戏 `gakumas`，不写死游戏服务器。

1. 授权：按第 1.1 节发起授权（`game=gakumas`、`serverId` 为空、`verifyCode=true`），玩家在授权页选服务器；领取到的 `serverId` 与通行证登录一起保存，登录有效期内每次启动直接使用。
2. 调用 `GET /launch/servers/{serverId}`：`access` 不是 `ok` 时提示可在通行证首页输入邀请码或切换通行证另选服务器；`ready` 为 false 时提示暂时无法启动。`endpoints` 的 SDK、游戏服务端与资源服务器地址随登录保存，并绑定到本进程（Hook 用它们改写 SDK、游戏 API 与资源请求）；一个进程只绑定一台服务器。
3. 开始游戏：调用 `/launch/servers/{serverId}/ticket`，再调用 `POST {endpoints.sdk}/passport/ticket-login`。
