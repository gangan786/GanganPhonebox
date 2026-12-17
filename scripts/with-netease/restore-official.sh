#!/usr/bin/env bash
# 还原成官方签名版本。有本地备份就直接换回，没有就跑官方安装脚本。
# 用法: bash scripts/with-netease/restore-official.sh
set -euo pipefail

APP="$HOME/Library/Application Support/PhoneBox/app"
PLIST="$HOME/Library/LaunchAgents/net.oxog.phonebox.agent.plist"
LABEL="gui/$(id -u)/net.oxog.phonebox.agent"
BACKUP="$APP.before-netease"

is_official() {
  [ -f "$1/PhoneBoxAgent" ] && codesign -dv "$1/PhoneBoxAgent" 2>&1 | grep -q '^Identifier=net\.oxog\.phonebox\.agent$'
}

# 旧版备份名: app.official-<版本>
if [ ! -d "$BACKUP" ]; then
  for old in "$APP".official-*; do
    [ -d "$old" ] || continue
    BACKUP="$old"
    break
  done
fi

launchctl bootout "$LABEL" 2>/dev/null || true
pkill -x PhoneBoxAgent 2>/dev/null || true
for _ in $(seq 1 20); do pgrep -x PhoneBoxAgent >/dev/null || break; sleep 0.25; done

if [ -d "$BACKUP" ] && is_official "$BACKUP"; then
  echo "==> 换回备份 $BACKUP"
  rm -rf "$APP.netease"
  mv "$APP" "$APP.netease"
  if ! mv "$BACKUP" "$APP"; then
    mv "$APP.netease" "$APP"
    echo "换回失败，原安装未改动。" >&2
    exit 1
  fi
  rm -rf "$APP.netease"
  launchctl bootstrap "gui/$(id -u)" "$PLIST" 2>/dev/null || launchctl load "$PLIST"
  PORT="$(cat "$HOME/Library/Application Support/PhoneBox/last-port" 2>/dev/null || echo 8765)"
  echo "已还原官方版本（自己构建的那份已删除）。"
  echo "设置页: http://127.0.0.1:$PORT"
else
  echo "==> 没有可用的官方备份，重新安装官方版本"
  curl -fsSL https://raw.githubusercontent.com/ersinkoc/phonebox/main/setup.sh | bash
fi
