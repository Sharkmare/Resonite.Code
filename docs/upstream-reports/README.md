# Upstream reports

Bugs in Resonite itself that this project ran into, written up so anyone can file them with Yellow Dog Man Studios on [Resonite-Issues](https://github.com/Yellow-Dog-Man/Resonite-Issues). Each report is laid out field for field as that tracker's bug form, ready to paste.

Every report here meets the bar the issue tracker sets:

- One bug per report, reproduced on the latest released build, which the report names.
- Search Resonite-Issues for the bug before filing (for the SyncArray report: `SyncArray`, `SetFrom`), and add to an existing issue instead of opening a second one.
- It reproduces on an unmodified client: no mod loader, no mods, no plugins.
- Only the steps needed to reproduce it, the exact messages or clicks, and what was expected.
- Attach the full engine log from the clean run, anonymized with the tool, never trimmed.
- Where the engine source makes the cause plain, it names the method and the fix.
- Describe engine code, do not paste it: FrooxEngine is closed source, so a report quotes at most a single condition.

A report stays here until the bug is fixed in a released build. Then it is deleted, along with any workaround in Resonite.Code that it explains.

| Report | Area | Reproduced on |
| --- | --- | --- |
| [SyncArray.SetFrom writes past the end instead of appending](syncarray-setfrom.md) | Data model, ResoniteLink | 2026.12.15.39 |

## How we verify

A report is reproduced on a second machine with its own copy of the build, started with no `-LoadAssembly` argument. Before the start, the copy's build number is matched to a Steam install of the same build, and every `.dll` and `.exe` in it is hashed against that install (the app-local `DotNetRuntime` against the .NET runtime it was copied from): outside the mod loader's own folders, none may differ and none may be extra. `winhttp.dll`, `version.dll`, Doorstop's files and `BepInEx` must be absent. Anything another run left in the install, such as a plugin folder, is moved out of it for the run and put back afterwards, every file's hash checked, so the install is the stock one. The mod loader's folders may sit on disk, but the log must show it never loaded: no `Loaded Extra Assembly`, no mod loader banner, no Harmony, BepInEx or Doorstop line.

The client is exited by closing its window, so the engine writes its log to the end. The attached log is that run's own engine log, put through an anonymizer: paths, the machine and account names, user, machine and device ids, LAN addresses and inventory names become placeholders, and every other byte is kept.
