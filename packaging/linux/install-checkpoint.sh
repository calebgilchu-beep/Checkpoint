#!/usr/bin/env bash
# Instalador de Checkpoint para Linux.
#   1. Revisa qué bibliotecas del sistema faltan (WebKitGTK 4.1, GTK 3, libnotify, FUSE 2, OpenSSL, ICU) y las instala
#      con el gestor de paquetes de tu distribución (apt, dnf, pacman, zypper), pidiendo confirmación.
#   2. Descarga el AppImage de tu arquitectura desde GitHub, comprueba su SHA-256 e instala la app con su acceso directo
#      en el menú, el icono y el tipo de archivo .checkpoint.
#
# Uso:  curl -fsSL https://github.com/calebgilchu-beep/Checkpoint/releases/latest/download/install-checkpoint.sh | bash
#       bash install-checkpoint.sh [--yes] [--system] [--no-deps] [--version X.Y.Z] [--appimage ARCHIVO] [--uninstall [--purge]]
#
# La versión portátil es el propio .AppImage: no necesita instalarse, solo chmod +x y ejecutarlo.
set -euo pipefail

REPO="calebgilchu-beep/Checkpoint"
YES=0; SYSTEM=0; DEPS=1; CKVER=""; LOCAL_APPIMAGE=""; UNINSTALL=0; PURGE=0

# ───────────── idioma ─────────────
case "${LC_ALL:-${LC_MESSAGES:-${LANG:-}}}" in es*) L=es ;; pt*) L=pt ;; *) L=en ;; esac
t() { case "$L" in es) printf '%s' "$1" ;; pt) printf '%s' "$3" ;; *) printf '%s' "$2" ;; esac; }
say()  { printf '\033[1;36m==>\033[0m %s\n' "$(t "$1" "$2" "$3")"; }
warn() { printf '\033[1;33m!!\033[0m %s\n' "$(t "$1" "$2" "$3")" >&2; }
die()  { printf '\033[1;31mxx\033[0m %s\n' "$(t "$1" "$2" "$3")" >&2; exit 1; }

usage() {
  t "Instalador de Checkpoint para Linux.

Uso: install-checkpoint.sh [opciones]
  --yes, -y          No preguntar (instala las dependencias que falten).
  --system           Instalar para todos los usuarios (/opt y /usr/local; necesita sudo).
  --no-deps          No comprobar ni instalar dependencias.
  --version X.Y.Z    Instalar esa versión en vez de la última.
  --appimage ARCHIVO Instalar un .AppImage que ya tengas (sin descargar nada).
  --uninstall        Desinstalar Checkpoint (conserva tus ajustes y portadas).
  --purge            Con --uninstall, borrar también ajustes y portadas.
" "Checkpoint installer for Linux.

Usage: install-checkpoint.sh [options]
  --yes, -y          Do not ask (installs any missing dependencies).
  --system           Install for all users (/opt and /usr/local; needs sudo).
  --no-deps          Do not check or install dependencies.
  --version X.Y.Z    Install that version instead of the latest.
  --appimage FILE    Install an .AppImage you already have (nothing is downloaded).
  --uninstall        Uninstall Checkpoint (keeps your settings and covers).
  --purge            With --uninstall, also delete settings and covers.
" "Instalador do Checkpoint para Linux.

Uso: install-checkpoint.sh [opções]
  --yes, -y          Não perguntar (instala as dependências que faltarem).
  --system           Instalar para todos os usuários (/opt e /usr/local; precisa de sudo).
  --no-deps          Não verificar nem instalar dependências.
  --version X.Y.Z    Instalar essa versão em vez da mais recente.
  --appimage ARQUIVO Instalar um .AppImage que você já tenha (nada é baixado).
  --uninstall        Desinstalar o Checkpoint (mantém ajustes e capas).
  --purge            Com --uninstall, apagar também ajustes e capas.
"
}

while [ $# -gt 0 ]; do
  case "$1" in
    -y|--yes) YES=1 ;;
    --system) SYSTEM=1 ;;
    --no-deps) DEPS=0 ;;
    --version) [ $# -ge 2 ] || die "Falta el valor de --version." "Missing value for --version." "Falta o valor de --version."; CKVER="${2#v}"; shift ;;
    --appimage) [ $# -ge 2 ] || die "Falta el archivo de --appimage." "Missing file for --appimage." "Falta o arquivo de --appimage."; LOCAL_APPIMAGE="$2"; shift ;;
    --uninstall) UNINSTALL=1 ;;
    --purge) PURGE=1 ;;
    -h|--help) usage; exit 0 ;;
    *) die "Opción desconocida: $1 (usa --help)." "Unknown option: $1 (use --help)." "Opção desconhecida: $1 (use --help)." ;;
  esac
  shift
done

[ "$(uname -s)" = "Linux" ] || die "Este instalador es solo para Linux." "This installer is for Linux only." "Este instalador é só para Linux."

# ───────────── dónde se instala ─────────────
if [ "$SYSTEM" = 1 ]; then
  APP_DIR="/opt/checkpoint"; BIN_LINK="/usr/local/bin/Checkpoint"
  APPS_DIR="/usr/share/applications"; ICON_DIR="/usr/share/icons/hicolor/256x256/apps"; MIME_ROOT="/usr/share/mime"
else
  DATA="${XDG_DATA_HOME:-$HOME/.local/share}"
  APP_DIR="$HOME/.local/bin"; BIN_LINK=""
  APPS_DIR="$DATA/applications"; ICON_DIR="$DATA/icons/hicolor/256x256/apps"; MIME_ROOT="$DATA/mime"
fi
if [ "$SYSTEM" = 1 ]; then APP="$APP_DIR/Checkpoint.AppImage"; else APP="$APP_DIR/Checkpoint"; fi
DESKTOP="$APPS_DIR/checkpoint.desktop"
MIME_XML="$MIME_ROOT/packages/checkpoint.xml"

SUDO=""
if [ "$SYSTEM" = 1 ] && [ "$(id -u)" -ne 0 ]; then
  command -v sudo >/dev/null 2>&1 || die "--system necesita sudo o ejecutarlo como root." "--system needs sudo or running as root." "--system precisa de sudo ou de root."
  SUDO="sudo"
fi
run_priv() { if [ -n "$SUDO" ]; then sudo "$@"; else "$@"; fi; }
target() { if [ "$SYSTEM" = 1 ]; then run_priv "$@"; else "$@"; fi; }

# ───────────── desinstalar ─────────────
if [ "$UNINSTALL" = 1 ]; then
  say "Desinstalando Checkpoint..." "Uninstalling Checkpoint..." "Desinstalando o Checkpoint..."
  for f in "$APP" "$BIN_LINK" "$DESKTOP" "$ICON_DIR/checkpoint.png" "$MIME_XML"; do
    [ -n "$f" ] && { [ -e "$f" ] || [ -L "$f" ]; } && target rm -f "$f"
  done
  [ "$SYSTEM" = 1 ] && [ -d "$APP_DIR" ] && target rmdir "$APP_DIR" 2>/dev/null || true
  command -v update-mime-database >/dev/null 2>&1 && target update-mime-database "$MIME_ROOT" >/dev/null 2>&1 || true
  command -v update-desktop-database >/dev/null 2>&1 && target update-desktop-database "$APPS_DIR" >/dev/null 2>&1 || true
  if [ "$PURGE" = 1 ]; then
    rm -rf "${XDG_CONFIG_HOME:-$HOME/.config}/ListaJuegos" "${XDG_DATA_HOME:-$HOME/.local/share}/ListaJuegos"
    say "Ajustes y portadas borrados." "Settings and covers deleted." "Ajustes e capas apagados."
  else
    say "Tus ajustes y portadas se han conservado (usa --purge para borrarlos)." "Your settings and covers were kept (use --purge to delete them)." "Seus ajustes e capas foram mantidos (use --purge para apagá-los)."
  fi
  say "Hecho." "Done." "Pronto."
  exit 0
fi

# ───────────── arquitectura ─────────────
case "$(uname -m)" in
  x86_64|amd64) ARCH="x86_64" ;;
  aarch64|arm64) ARCH="aarch64" ;;
  *) die "Arquitectura no compatible: $(uname -m) (hay versiones para x86_64 y aarch64)." "Unsupported architecture: $(uname -m) (x86_64 and aarch64 builds exist)." "Arquitetura não compatível: $(uname -m) (há versões para x86_64 e aarch64)." ;;
esac

# ───────────── gestor de paquetes ─────────────
# En un subshell: os-release define VERSION y pisaría la nuestra
IDS=" $( . /etc/os-release 2>/dev/null; printf '%s %s' "${ID:-}" "${ID_LIKE:-}" ) "
PM=""
case "$IDS" in
  *" debian "*|*" ubuntu "*) PM="apt" ;;
  *" fedora "*|*" rhel "*|*" centos "*) PM="dnf" ;;
  *" arch "*) PM="pacman" ;;
  *" suse "*|*" opensuse "*) PM="zypper" ;;
  *" alpine "*) die "Alpine (musl) no es compatible: Checkpoint necesita glibc." "Alpine (musl) is not supported: Checkpoint needs glibc." "Alpine (musl) não é compatível: o Checkpoint precisa de glibc." ;;
esac
if [ -z "$PM" ]; then
  for c in apt-get dnf pacman zypper; do command -v "$c" >/dev/null 2>&1 && { PM="${c/apt-get/apt}"; break; }; done
fi

# ───────────── dependencias ─────────────
have_lib() {   # have_lib libfoo.so.N...
  local pat="$1"
  if command -v ldconfig >/dev/null 2>&1 && ldconfig -p 2>/dev/null | grep -q "$pat"; then return 0; fi
  ls /usr/lib*/"$pat"* /usr/lib/*-linux-gnu/"$pat"* /lib*/"$pat"* /lib/*-linux-gnu/"$pat"* 2>/dev/null | grep -q . && return 0
  return 1
}

MISSING_NAMES=""; MISSING_PKGS=""
need() {   # need "nombre legible" patrón-de-biblioteca paquete-apt paquete-dnf paquete-pacman paquete-zypper
  local name="$1" pat="$2" pkg=""
  have_lib "$pat" && { printf '  \033[32m✓\033[0m %s\n' "$name"; return 0; }
  case "$PM" in apt) pkg="$3" ;; dnf) pkg="$4" ;; pacman) pkg="$5" ;; zypper) pkg="$6" ;; esac
  printf '  \033[31m✗\033[0m %s\n' "$name"
  MISSING_NAMES="$MISSING_NAMES $name"
  [ -n "$pkg" ] && MISSING_PKGS="$MISSING_PKGS $pkg"
  return 0
}

apt_pick() {   # primer paquete que exista en los repositorios (los nombres cambiaron con la transición t64 de Debian/Ubuntu)
  local p
  for p in "$@"; do apt-cache show "$p" >/dev/null 2>&1 && { printf '%s' "$p"; return 0; }; done
  printf '%s' "$1"
}

check_deps() {
  say "Revisando dependencias del sistema..." "Checking system dependencies..." "Verificando dependências do sistema..."
  local fuse="libfuse2" ssl="libssl3" icu="libicu" gtk="libgtk-3-0"
  if [ "$PM" = apt ]; then
    gtk="$(apt_pick libgtk-3-0t64 libgtk-3-0)"; fuse="$(apt_pick libfuse2t64 libfuse2)"; ssl="$(apt_pick libssl3t64 libssl3 libssl1.1)"
    icu="$(apt-cache search --names-only '^libicu[0-9]+$' 2>/dev/null | awk '{print $1}' | sort -V | tail -1)"; icu="${icu:-libicu-dev}"
  fi
  need "WebKitGTK 4.1" "libwebkit2gtk-4.1.so.0" "libwebkit2gtk-4.1-0" "webkit2gtk4.1" "webkit2gtk-4.1" "libwebkit2gtk-4_1-0"
  need "GTK 3" "libgtk-3.so.0" "$gtk" "gtk3" "gtk3" "libgtk-3-0"
  need "libnotify" "libnotify.so.4" "libnotify4" "libnotify" "libnotify" "libnotify4"
  need "FUSE 2 (AppImage)" "libfuse.so.2" "$fuse" "fuse-libs" "fuse2" "libfuse2"
  need "OpenSSL" "libssl.so" "$ssl" "openssl-libs" "openssl" "libopenssl3"
  need "ICU" "libicuuc.so" "$icu" "libicu" "icu" "libicu"
  if ! command -v curl >/dev/null 2>&1 && ! command -v wget >/dev/null 2>&1; then
    MISSING_NAMES="$MISSING_NAMES curl"; MISSING_PKGS="$MISSING_PKGS curl"; printf '  \033[31m✗\033[0m curl/wget\n'
  fi
  command -v sha256sum >/dev/null 2>&1 || warn "No hay sha256sum: no se podrá comprobar la descarga." "sha256sum not found: the download cannot be verified." "sha256sum não encontrado: não será possível verificar o download."
}

install_deps() {
  [ -n "$MISSING_NAMES" ] || { say "Todas las dependencias están instaladas." "All dependencies are installed." "Todas as dependências estão instaladas."; return 0; }
  if [ -z "$PM" ] || [ -z "$MISSING_PKGS" ]; then
    warn "No reconozco el gestor de paquetes. Instala a mano:$MISSING_NAMES" "Package manager not recognised. Install manually:$MISSING_NAMES" "Gerenciador de pacotes não reconhecido. Instale manualmente:$MISSING_NAMES"
    return 0
  fi
  local pre="" cmd=""
  [ "$(id -u)" -eq 0 ] || pre="sudo"
  case "$PM" in
    apt)    cmd="apt-get install -y$MISSING_PKGS"; upd="apt-get update" ;;
    dnf)    cmd="dnf install -y$MISSING_PKGS"; upd="" ;;
    pacman) cmd="pacman -S --needed --noconfirm$MISSING_PKGS"; upd="" ;;
    zypper) cmd="zypper --non-interactive install$MISSING_PKGS"; upd="" ;;
  esac
  if [ -n "$pre" ] && ! command -v sudo >/dev/null 2>&1; then
    warn "Faltan paquetes y no hay sudo. Como administrador ejecuta: $cmd" "Packages are missing and there is no sudo. As administrator run: $cmd" "Faltam pacotes e não há sudo. Como administrador execute: $cmd"
    return 0
  fi
  say "Faltan:$MISSING_NAMES" "Missing:$MISSING_NAMES" "Faltam:$MISSING_NAMES"
  printf '    %s %s\n' "$pre" "$cmd"
  if [ "$YES" != 1 ]; then
    local ans=""
    if [ -r /dev/tty ]; then
      printf '%s [S/n] ' "$(t '¿Instalarlas ahora?' 'Install them now?' 'Instalá-las agora?')" >/dev/tty
      read -r ans </dev/tty || ans=""
    fi
    case "$ans" in n|N|no|NO|nao|não) warn "Dependencias sin instalar: puede que Checkpoint no arranque." "Dependencies not installed: Checkpoint may not start." "Dependências não instaladas: o Checkpoint pode não iniciar."; return 0 ;; esac
  fi
  [ -n "${upd:-}" ] && $pre $upd
  if ! $pre $cmd; then
    warn "No se pudieron instalar todas las dependencias. Continúo, pero revisa el error de arriba." "Not all dependencies could be installed. Continuing, but check the error above." "Nem todas as dependências puderam ser instaladas. Continuando, mas veja o erro acima."
  fi
}

if [ "$DEPS" = 1 ]; then check_deps; install_deps; fi

# ───────────── obtener el AppImage ─────────────
TMP="$(mktemp -d)"; trap 'rm -rf "$TMP"' EXIT
fetch() {   # fetch URL DESTINO
  if command -v curl >/dev/null 2>&1; then curl -fsSL --retry 3 -o "$2" "$1"; else wget -q -O "$2" "$1"; fi
}

if [ -n "$LOCAL_APPIMAGE" ]; then
  [ -f "$LOCAL_APPIMAGE" ] || die "No existe el archivo: $LOCAL_APPIMAGE" "File not found: $LOCAL_APPIMAGE" "Arquivo não encontrado: $LOCAL_APPIMAGE"
  cp "$LOCAL_APPIMAGE" "$TMP/Checkpoint.AppImage"
else
  command -v curl >/dev/null 2>&1 || command -v wget >/dev/null 2>&1 || die "Hace falta curl o wget." "curl or wget is required." "É preciso curl ou wget."
  if [ -z "$CKVER" ]; then
    say "Buscando la última versión..." "Looking for the latest version..." "Procurando a versão mais recente..."
    fetch "https://api.github.com/repos/$REPO/releases/latest" "$TMP/latest.json" || die "No se pudo consultar GitHub." "Could not reach GitHub." "Não foi possível consultar o GitHub."
    CKVER="$(sed -n 's/.*"tag_name"[[:space:]]*:[[:space:]]*"v\{0,1\}\([0-9][0-9.]*\)".*/\1/p' "$TMP/latest.json" | head -1)"
    [ -n "$CKVER" ] || die "No se encontró ninguna versión publicada." "No published version found." "Nenhuma versão publicada encontrada."
  fi
  NAME="Checkpoint-$CKVER-$ARCH.AppImage"
  BASE="https://github.com/$REPO/releases/download/v$CKVER"
  say "Descargando $NAME..." "Downloading $NAME..." "Baixando $NAME..."
  fetch "$BASE/$NAME" "$TMP/Checkpoint.AppImage" || die "No se pudo descargar $NAME (¿existe la versión $CKVER para $ARCH?)." "Could not download $NAME (does version $CKVER exist for $ARCH?)." "Não foi possível baixar $NAME (a versão $CKVER existe para $ARCH?)."
  if command -v sha256sum >/dev/null 2>&1; then
    fetch "$BASE/SHA256SUMS.txt" "$TMP/SHA256SUMS.txt" || die "No se pudo descargar SHA256SUMS.txt; no instalo algo sin comprobar." "Could not download SHA256SUMS.txt; not installing anything unverified." "Não foi possível baixar SHA256SUMS.txt; não instalo nada sem verificar."
    WANT="$(grep -i "[[:space:]]\*\{0,1\}$NAME\$" "$TMP/SHA256SUMS.txt" | awk '{print $1}' | head -1 | tr 'A-F' 'a-f')"
    GOT="$(sha256sum "$TMP/Checkpoint.AppImage" | awk '{print $1}')"
    [ -n "$WANT" ] && [ "$WANT" = "$GOT" ] || die "La suma SHA-256 no coincide. No se instala." "The SHA-256 checksum does not match. Not installing." "A soma SHA-256 não confere. Não será instalado."
    say "SHA-256 correcto." "SHA-256 verified." "SHA-256 verificado."
  fi
fi
chmod +x "$TMP/Checkpoint.AppImage"

# ───────────── instalar ─────────────
say "Instalando en $APP..." "Installing to $APP..." "Instalando em $APP..."
target mkdir -p "$APP_DIR" "$APPS_DIR" "$ICON_DIR" "$MIME_ROOT/packages"
target install -m 755 "$TMP/Checkpoint.AppImage" "$APP.new"
target mv -f "$APP.new" "$APP"
if [ -n "$BIN_LINK" ]; then target ln -sf "$APP" "$BIN_LINK"; fi

# Icono y tipo de archivo, sacados del propio AppImage (no hace falta FUSE para extraer)
( cd "$TMP" && APPIMAGE_EXTRACT_AND_RUN=1 "$TMP/Checkpoint.AppImage" --appimage-extract 'checkpoint.png' >/dev/null 2>&1 \
  && APPIMAGE_EXTRACT_AND_RUN=1 "$TMP/Checkpoint.AppImage" --appimage-extract 'usr/share/mime/packages/checkpoint.xml' >/dev/null 2>&1 ) || true
[ -f "$TMP/squashfs-root/checkpoint.png" ] && target install -m 644 "$TMP/squashfs-root/checkpoint.png" "$ICON_DIR/checkpoint.png"
[ -f "$TMP/squashfs-root/usr/share/mime/packages/checkpoint.xml" ] && target install -m 644 "$TMP/squashfs-root/usr/share/mime/packages/checkpoint.xml" "$MIME_XML"

# Sin FUSE 2 un AppImage no se monta: se le pide que se extraiga solo al arrancar
EXEC="$APP"
if ! have_lib "libfuse.so.2"; then EXEC="env APPIMAGE_EXTRACT_AND_RUN=1 $APP"; fi
cat > "$TMP/checkpoint.desktop" <<EOF
[Desktop Entry]
Type=Application
Name=Checkpoint
GenericName=Game list editor
GenericName[es]=Editor de listas de juegos
GenericName[pt]=Editor de listas de jogos
Comment=Create and edit game lists in .txt, .md and .checkpoint
Comment[es]=Crea y edita listas de juegos en .txt, .md y .checkpoint
Comment[pt]=Crie e edite listas de jogos em .txt, .md e .checkpoint
Exec=$EXEC %f
Icon=checkpoint
Terminal=false
Categories=Utility;Game;
MimeType=application/x-checkpoint;text/plain;text/markdown;
StartupWMClass=Checkpoint
X-AppImage-Integrate=false
EOF
target install -m 644 "$TMP/checkpoint.desktop" "$DESKTOP"
command -v update-mime-database >/dev/null 2>&1 && target update-mime-database "$MIME_ROOT" >/dev/null 2>&1 || true
command -v update-desktop-database >/dev/null 2>&1 && target update-desktop-database "$APPS_DIR" >/dev/null 2>&1 || true
command -v gtk-update-icon-cache >/dev/null 2>&1 && [ "$SYSTEM" = 1 ] && target gtk-update-icon-cache -q -t -f /usr/share/icons/hicolor >/dev/null 2>&1 || true
[ "$SYSTEM" = 1 ] || { command -v xdg-mime >/dev/null 2>&1 && xdg-mime default checkpoint.desktop application/x-checkpoint >/dev/null 2>&1 || true; }

say "Checkpoint se ha instalado. Búscalo en el menú de aplicaciones o ejecuta: $APP" "Checkpoint is installed. Find it in the applications menu or run: $APP" "O Checkpoint foi instalado. Procure-o no menu de aplicativos ou execute: $APP"
if [ "$SYSTEM" != 1 ]; then
  case ":$PATH:" in *":$APP_DIR:"*) ;; *) warn "$APP_DIR no está en tu PATH; añádelo si quieres ejecutar «Checkpoint» desde la terminal." "$APP_DIR is not in your PATH; add it if you want to run “Checkpoint” from the terminal." "$APP_DIR não está no seu PATH; adicione-o se quiser executar “Checkpoint” no terminal." ;; esac
  say "Se actualizará solo desde la propia app (Ajustes › Actualizaciones)." "It updates itself from inside the app (Settings › Updates)." "Ele se atualiza pelo próprio aplicativo (Ajustes › Atualizações)."
else
  say "Instalado para todos los usuarios: las actualizaciones se hacen volviendo a ejecutar este instalador." "Installed for all users: update by running this installer again." "Instalado para todos os usuários: atualize executando este instalador de novo."
fi
