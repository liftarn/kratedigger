#!/usr/bin/env bash
set -euo pipefail

VERSION="${1:-1.0.0}"
# Sanitize version string for Debian/RPM (e.g. strip leading 'v' and replace hyphens with dots if needed)
PKG_VERSION="${VERSION#v}"
PKG_VERSION="${PKG_VERSION//-/.}"

PUBLISH_DIR="publish/linux-x64"
OUT_DIR="dist-desktop"
ICON_SVG="desktop-avalonia/Assets/kratedigger-app-icon.svg"
DESKTOP_FILE="desktop-avalonia/packaging/linux/kratedigger.desktop"

if [ ! -f "$PUBLISH_DIR/Kratedigger" ]; then
  echo "Missing published binary at $PUBLISH_DIR/Kratedigger" >&2
  exit 1
fi

mkdir -p "$OUT_DIR"

# Render 256x256 PNG icon if rsvg-convert is available
ICON_PNG_TMP=""
if command -v rsvg-convert >/dev/null 2>&1; then
  ICON_PNG_TMP="$(mktemp -t kratedigger-icon-XXXXXX.png)"
  rsvg-convert -w 256 -h 256 "$ICON_SVG" -o "$ICON_PNG_TMP"
fi

# ---------------------------------------------------------------------------
# 1. Build Debian/Ubuntu .deb package
# ---------------------------------------------------------------------------
DEB_ROOT="$(mktemp -d)"
chmod 0755 "$DEB_ROOT"
mkdir -p \
  "$DEB_ROOT/DEBIAN" \
  "$DEB_ROOT/usr/lib/kratedigger" \
  "$DEB_ROOT/usr/bin" \
  "$DEB_ROOT/usr/share/applications" \
  "$DEB_ROOT/usr/share/icons/hicolor/scalable/apps"

cp -a "$PUBLISH_DIR/." "$DEB_ROOT/usr/lib/kratedigger/"
chmod 0755 "$DEB_ROOT/usr/lib/kratedigger/Kratedigger"
ln -s /usr/lib/kratedigger/Kratedigger "$DEB_ROOT/usr/bin/kratedigger"

install -m 0644 "$DESKTOP_FILE" "$DEB_ROOT/usr/share/applications/kratedigger.desktop"
install -m 0644 "$ICON_SVG" "$DEB_ROOT/usr/share/icons/hicolor/scalable/apps/kratedigger.svg"

if [ -n "$ICON_PNG_TMP" ] && [ -f "$ICON_PNG_TMP" ]; then
  mkdir -p "$DEB_ROOT/usr/share/icons/hicolor/256x256/apps"
  install -m 0644 "$ICON_PNG_TMP" "$DEB_ROOT/usr/share/icons/hicolor/256x256/apps/kratedigger.png"
fi

INSTALLED_SIZE="$(du -sk "$DEB_ROOT/usr" | awk '{print $1}')"

cat > "$DEB_ROOT/DEBIAN/control" <<EOF
Package: kratedigger
Version: ${PKG_VERSION}
Section: sound
Priority: optional
Architecture: amd64
Installed-Size: ${INSTALLED_SIZE}
Depends: libc6, libx11-6, libice6, libsm6, libfontconfig1
Maintainer: Kratedigger Maintainers <noreply@kratedigger.local>
Description: Directory-indexed music library, smart playlists, and scrobbler
 Cross-platform local music player and library manager supporting FLAC, MP3,
 OGG, and WAV with smart playlists, listening statistics, and Last.fm /
 Libre.fm / ListenBrainz scrobbling.
EOF

cat > "$DEB_ROOT/DEBIAN/postinst" <<'EOF'
#!/bin/sh
set -e
if command -v update-desktop-database >/dev/null 2>&1; then
  update-desktop-database -q /usr/share/applications || true
fi
if command -v gtk-update-icon-cache >/dev/null 2>&1; then
  gtk-update-icon-cache -q -t -f /usr/share/icons/hicolor || true
fi
EOF
chmod 0755 "$DEB_ROOT/DEBIAN/postinst"

cat > "$DEB_ROOT/DEBIAN/postrm" <<'EOF'
#!/bin/sh
set -e
if command -v update-desktop-database >/dev/null 2>&1; then
  update-desktop-database -q /usr/share/applications || true
fi
if command -v gtk-update-icon-cache >/dev/null 2>&1; then
  gtk-update-icon-cache -q -t -f /usr/share/icons/hicolor || true
fi
EOF
chmod 0755 "$DEB_ROOT/DEBIAN/postrm"

dpkg-deb --build --root-owner-group "$DEB_ROOT" "$OUT_DIR/Kratedigger-linux-x64.deb"
rm -rf "$DEB_ROOT"
echo "Created $OUT_DIR/Kratedigger-linux-x64.deb"

# ---------------------------------------------------------------------------
# 2. Build Fedora/RHEL/openSUSE .rpm package (when rpmbuild is available)
# ---------------------------------------------------------------------------
if command -v rpmbuild >/dev/null 2>&1; then
  RPM_TOP="$(mktemp -d)"
  mkdir -p "$RPM_TOP"/{BUILD,BUILDROOT,RPMS,SOURCES,SPECS,SRPMS}

  PKG_STAGE="$RPM_TOP/SOURCES/stage"
  mkdir -p \
    "$PKG_STAGE/usr/lib/kratedigger" \
    "$PKG_STAGE/usr/bin" \
    "$PKG_STAGE/usr/share/applications" \
    "$PKG_STAGE/usr/share/icons/hicolor/scalable/apps"

  cp -a "$PUBLISH_DIR/." "$PKG_STAGE/usr/lib/kratedigger/"
  chmod 0755 "$PKG_STAGE/usr/lib/kratedigger/Kratedigger"
  ln -s /usr/lib/kratedigger/Kratedigger "$PKG_STAGE/usr/bin/kratedigger"
  install -m 0644 "$DESKTOP_FILE" "$PKG_STAGE/usr/share/applications/kratedigger.desktop"
  install -m 0644 "$ICON_SVG" "$PKG_STAGE/usr/share/icons/hicolor/scalable/apps/kratedigger.svg"

  ICON_PNG_LINE=""
  if [ -n "$ICON_PNG_TMP" ] && [ -f "$ICON_PNG_TMP" ]; then
    mkdir -p "$PKG_STAGE/usr/share/icons/hicolor/256x256/apps"
    install -m 0644 "$ICON_PNG_TMP" "$PKG_STAGE/usr/share/icons/hicolor/256x256/apps/kratedigger.png"
    ICON_PNG_LINE="/usr/share/icons/hicolor/256x256/apps/kratedigger.png"
  fi

  cat > "$RPM_TOP/SPECS/kratedigger.spec" <<EOF
%global debug_package %{nil}
%define __os_install_post %{nil}

Name:           kratedigger
Version:        ${PKG_VERSION}
Release:        1%{?dist}
Summary:        Directory-indexed music library, smart playlists, and scrobbler
License:        MIT
BuildArch:      x86_64
AutoReqProv:    no

%description
Cross-platform local music player and library manager supporting FLAC, MP3,
OGG, and WAV with smart playlists, listening statistics, and Last.fm /
Libre.fm / ListenBrainz scrobbling.

%install
mkdir -p %{buildroot}
cp -a ${PKG_STAGE}/* %{buildroot}/

%files
/usr/lib/kratedigger
/usr/bin/kratedigger
/usr/share/applications/kratedigger.desktop
/usr/share/icons/hicolor/scalable/apps/kratedigger.svg
${ICON_PNG_LINE}
EOF

  rpmbuild --define "_topdir $RPM_TOP" -bb "$RPM_TOP/SPECS/kratedigger.spec"
  RPM_BUILT="$(find "$RPM_TOP/RPMS" -name '*.rpm' | head -n 1)"
  cp "$RPM_BUILT" "$OUT_DIR/Kratedigger-linux-x64.rpm"
  rm -rf "$RPM_TOP"
  echo "Created $OUT_DIR/Kratedigger-linux-x64.rpm"
fi

if [ -n "$ICON_PNG_TMP" ]; then
  rm -f "$ICON_PNG_TMP"
fi
