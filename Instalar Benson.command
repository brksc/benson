#!/bin/zsh
# Monta o Benson com o plano Claude e coloca em Aplicativos.
set -euo pipefail
cd "$(dirname "$0")"
clear
echo "Montando o seu Benson. Na primeira vez leva alguns minutos."
if ! xcrun --find swift >/dev/null 2>&1; then
  echo "Falta o Xcode. Instale pela App Store, abra uma vez e rode este arquivo de novo."
  open "macappstore://apps.apple.com/app/id497799835"
  exit 1
fi
BENSON_PERSONAL_BUILD=1 BENSON_SKIP_LLAMA_SERVER=1 zsh ./scripts/build_app.sh
osascript -e 'tell application id "com.kenveroworks.benson" to quit' >/dev/null 2>&1 || true
DEST="/Applications/Benson.app"
if [[ -d "$DEST" ]]; then
  OLD="$HOME/Desktop/Benson anterior $(date +%Y-%m-%d-%H%M%S).app"
  mv "$DEST" "$OLD"
  echo "O Benson que estava instalado foi para a Mesa: $OLD"
fi
ditto build/Benson.app "$DEST"
open "$DEST"
echo "Pronto. O Benson está aberto na barra de menus."
