<img width="1500" height="510" alt="ascending-spider-github-banner" src="https://github.com/user-attachments/assets/817c3772-4288-4f8d-8fdb-0a71c507612c" />

---

**Ascending Spider** is a twist on the classic Spider Solitaire. Instead of building sequences from King down to Ace, your goal is to build them _ascending: from Ace to King_. Choose one- or two-suit deals and play in one of three modes:

- **Standard:** classic solitaire with no time limit.
- **Blitz:** collect all suits within three minutes.
- **Endless:** collect suits, receive new decks, and set records for the most loops completed.

Win games, earn achievements, and unlock card backs. The game is translated into English, Russian, Spanish, Chinese, and Japanese.

## Controls

- **Left mouse button:** drag and drop cards; a short click auto-moves.
- **Z:** undo move.
- **H:** hint.
- **F:** toggle fullscreen.
- **Esc:** pause or return to the menu.

## Release packages

The release script produces self-contained x64 builds:

- **Windows:** per-user Setup EXE and portable ZIP.
- **Linux:** Debian/Ubuntu amd64 DEB installer and portable TAR.GZ.

On Windows 10+, Setup installs for the current user without administrator access. On Debian or Ubuntu amd64, install the DEB with `sudo apt install ./AscendingSpider-<version>-linux-x64.deb`. For the portable Linux archive, extract it and execute `./run.sh`.

Linux builds include the .NET runtime, SDL2, and OpenAL and require glibc 2.28 or newer. A desktop Linux system also needs its usual X11 or Wayland, OpenGL, and audio libraries; the DEB declares the Debian/Ubuntu dependencies. The Linux package has been built and its archive and executable metadata checked, but it has not yet been launched on a desktop Linux system.

## Build from source

Install the .NET 10 SDK and Inno Setup 7. On Windows, use PowerShell 7 to create the release packages.

```powershell
dotnet restore .\AscendingSpider.slnx
dotnet build .\AscendingSpider.slnx --no-restore -c Release
.\scripts\publish-all.ps1 -Version 0.3.3
```

The release script writes the installers and portable archives to `artifacts/release/<version>/`.
