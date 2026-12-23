#!/usr/bin/env bash
# Links the extension into GNOME, so edits here are picked up at the next login.
set -e
ID=hammo@pranavsp025.github.io
DIR="$HOME/.local/share/gnome-shell/extensions"
mkdir -p "$DIR"
ln -sfn "$(cd "$(dirname "$0")" && pwd)/extension" "$DIR/$ID"
echo "Installed. Log out and in, then run: gnome-extensions enable $ID"
