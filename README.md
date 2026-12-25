# Murmur — local voice-to-task list

A small, PC-only prototype for turning spoken notes into a clear, prioritized to-do list. Built for the “did I forget something?” anxiety loop: capture what is on your mind, then trust a single list to hold it.

**This is the interface demo.** Live microphone recording and audio upload are the next add-on. Everything else is interactive and uses sample notes.

![Murmur interface](previewneat.png)

## Run it

There is nothing to install beyond Node.js, and no account or network connection is needed. The dashboard and the desktop buddy are two independent apps that you launch separately.

**Dashboard.** Double-click **`start.bat`** to run the server and open [http://127.0.0.1:4173](http://127.0.0.1:4173), or run `node serve.mjs` and open that address yourself.

**Desktop buddy (Windows 64-bit, optional).** Double-click **`start-buddy.bat`**. On first use it compiles `buddy\*.cs` into `MurmurBuddy.exe` with the C# compiler that ships with .NET Framework 4.x (via `build-buddy.bat`); after that it just launches the app. No PowerShell runtime or extra packages are needed. The buddy starts and runs on its own, without a console window and without starting or stopping the server.

- Drag the orange circle anywhere on screen and click it for a gentle check-in.
- Its notification-area tray icon lets you show/hide the buddy and retry, pin or quit it.
- **Open dashboard** opens the dashboard page in your browser. The page only loads while the server is running (start `start.bat` or `node serve.mjs` first).
- Quitting the buddy leaves the dashboard and server untouched, and closing the server does not close the buddy.
- The buddy tries to pin itself to all Windows virtual desktops so it stays visible when you switch desktops. That uses undocumented shell interfaces; if it stops following you, enable taskbar visibility in the tray menu, then open Task View (`Win+Tab`), right-click the buddy and choose **Show this window on all desktops**.

The buddy is a companion reminder, not part of the task list: dashboard tasks and buddy state are not synced yet.

## Try the demo

1. Click **Try a sample note**. It runs a short processing animation, adds three prioritized tasks and saves the note to **History**.
2. Click **Review** in the confirmation, or open **History** to view the transcript and its linked tasks.
3. Try editing a task, changing its priority, completing it, or deleting it. Everything is click-based.
4. Use **Settings** to remove the sample data and try the empty state.

## What is included

- **Tasks** — add, edit, complete, set High / Medium / Low priority, delete, and undo.
- **Calendar-style squares** — active tasks are large square tiles laid out in rows, left to right. They are ordered by priority only; placement has no date meaning and there is no date sorting.
- **History** — sample notes with their linked tasks, transcript view, add task from a note, delete a note while keeping its tasks.
- **Local persistence** — tasks and notes stay in this browser’s `localStorage`. There is no server, database, account, analytics or cloud service.
- **PC layout** — designed for a desktop browser at 1024px and wider. No mobile layout is included.
- **English only.**

## Speech add-on (not wired yet)

**Start recording** and **Upload audio** currently show a notice explaining that speech capture is coming in the next add-on. The demo uses fixed sample notes instead.

Draft speech files (`server.py`, `setup_models.py`, `requirements.txt`) are left in the project as a starting point for that add-on, but are **not** required to run or use this interface. The intended local stack is a browser audio capture → local FastAPI service → English-only Whisper (`faster-whisper-small.en`) → local Qwen task extraction.

## Project layout

```text
web/                Interface (vanilla HTML, CSS, JS)
  index.html
  style.css
  app.js
  assets/           Illustration, icons, fonts
buddy/              Desktop buddy source (C# 5 + WPF, Buddy.xaml)
serve.mjs           Tiny local static server
start.bat           Dashboard launcher (server + browser)
build-buddy.bat     Builds MurmurBuddy.exe from buddy\*.cs
start-buddy.bat     Builds the buddy if missing, then launches it
MurmurBuddy.exe     Built buddy app (generated locally, not checked in)
preview.png         Interface screenshot
```

`buddy\` is a standalone, always-on-top native Windows widget with its own local timer. It does not read your tasks, listen to audio, or sync with the dashboard; it only opens the dashboard URL in your browser when asked.

## Prototype boundaries

- Fixed sample notes demonstrate extraction; no real speech or language model runs in the interface yet.
- Priority is assigned from the sample data. Editing is manual for now.
- The desktop buddy is a Windows 64-bit companion and reminder, independent of the dashboard and not part of the task list or speech features. There is no sync between the two yet.
- This is a personal productivity prototype, not a medical service or a diagnosis tool.
