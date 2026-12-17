#!/usr/bin/env bash
# 重新编译「网易云优先」的 PhoneBox Agent，并替换本机安装。
# 用法: bash scripts/with-netease/rebuild-and-install.sh
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
APP="$HOME/Library/Application Support/PhoneBox/app"
PLIST="$HOME/Library/LaunchAgents/net.oxog.phonebox.agent.plist"
LABEL="gui/$(id -u)/net.oxog.phonebox.agent"
OUT="$ROOT/out-osx-arm64"
BACKUP="$APP.before-netease"

export PATH="$HOME/.dotnet:$PATH"
export DOTNET_CLI_TELEMETRY_OPTOUT=1

# 官方二进制用 net.oxog.phonebox.agent 这个签名标识；自己重签的安装不是这个标识
is_official() {
  [ -f "$1/PhoneBoxAgent" ] && codesign -dv "$1/PhoneBoxAgent" 2>&1 | grep -q '^Identifier=net\.oxog\.phonebox\.agent$'
}

echo "==> 编译 (osx-arm64, self-contained)"
dotnet publish "$ROOT/agent/PhoneBox.Agent" -c Release -f net10.0 -r osx-arm64 \
  --self-contained true -p:PublishSingleFile=true -o "$OUT" --nologo -v q

echo "==> 停止代理"
launchctl bootout "$LABEL" 2>/dev/null || true
pkill -x PhoneBoxAgent 2>/dev/null || true
for _ in $(seq 1 20); do pgrep -x PhoneBoxAgent >/dev/null || break; sleep 0.25; done

# 早先的备份可能仍叫 app.official-<版本>：确认是官方签名后统一改成脚本约定的名字
if [ ! -d "$BACKUP" ]; then
  for old in "$APP".official-*; do
    [ -d "$old" ] || continue
    if is_official "$old"; then
      echo "==> 接管已有官方备份 $old"
      mv "$old" "$BACKUP"
      break
    fi
  done
fi

if [ ! -d "$BACKUP" ]; then
  if is_official "$APP"; then
    echo "==> 首次替换，备份当前官方版本到 $BACKUP"
    cp -R "$APP" "$BACKUP"
  else
    # 不能把改造版当成「官方备份」，否则 restore-official.sh 换回的仍是改造版
    echo "警告: 没有官方备份，当前安装也不是官方签名版本；不会把它当成还原备份。" >&2
    echo "      继续替换，但 restore-official.sh 将重新安装官方版本。" >&2
  fi
fi

echo "==> 替换 $APP"
rm -rf "$APP.new" "$APP.old"
cp -R "$OUT" "$APP.new"
xattr -dr com.apple.quarantine "$APP.new" 2>/dev/null || true
codesign --force --sign - "$APP.new/PhoneBoxAgent" >/dev/null 2>&1 || true
mv "$APP" "$APP.old"
if ! mv "$APP.new" "$APP"; then
  mv "$APP.old" "$APP"
  echo "替换失败，原安装已恢复。" >&2
  exit 1
fi
rm -rf "$APP.old"

echo "==> 启动"
launchctl bootstrap "gui/$(id -u)" "$PLIST" 2>/dev/null || launchctl load "$PLIST"

PORT="$(cat "$HOME/Library/Application Support/PhoneBox/last-port" 2>/dev/null || echo 8765)"
for _ in $(seq 1 30); do
  if curl -sS --max-time 2 "http://127.0.0.1:$PORT/api/info" >/dev/null 2>&1; then break; fi
  sleep 0.7
done
if ! curl -sS --max-time 3 "http://127.0.0.1:$PORT/api/info" >/dev/null 2>&1; then
  echo "代理没有在 http://127.0.0.1:$PORT 上起来，看日志: $HOME/Library/Application Support/PhoneBox/agent.log" >&2
  exit 1
fi
echo "==> 状态"
curl -sS --max-time 3 "http://127.0.0.1:$PORT/api/info" | head -c 200; echo
echo "设置页: http://127.0.0.1:$PORT"
