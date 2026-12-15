# SyncArray.SetFrom writes past the end instead of appending

Each section below is one field of the Resonite-Issues bug form, ready to paste.

## Title

SyncArray.SetFrom throws on any value past the end, so ResoniteLink cannot fill or grow an array

## Describe the bug?

Setting a sync array to a list longer than its current length throws a `NullReferenceException` in `SyncArrayBase.SetElement`. Over ResoniteLink, every `addComponent` with a non-empty array member fails, and so does every `updateComponent` that makes an array longer. The array stays as it was.

## To Reproduce

- Save this as `Config.json`. It opens a private Grid world with ResoniteLink on port 39540 at start:
  `{"autoStartWorlds":[{"isEnabled":true,"loadWorldPresetName":"Grid","accessLevel":"Private","enableResoniteLink":true,"forceResoniteLinkPort":39540}]}`
- Start the client with no mods and `-EngineConfig <path>\Config.json`.
- On the same machine, in PowerShell, send this one message with the attached script:
  `.\syncarray-setfrom.ps1 -Port 39540 -Message '<the message>'`
  `{"$type":"addComponent","messageId":"1","containerSlotId":"Root","data":{"componentType":"[FrooxEngine]FrooxEngine.ValueArray<int>","members":{"Values":{"$type":"int[]","values":[7]}}}}`
- The reply is `success: false` with `System.NullReferenceException` at `SyncArrayBase`1.SetElement`, and the log shows the same exception.
- Close the client's window.

## Reproduction Item/World

N/A. The script is attached: [syncarray-setfrom.ps1](syncarray-setfrom.ps1), a plain WebSocket client for Windows PowerShell. With `-Message` it sends that one message. Without it, it adds a slot, a `ValueArray<int>` with an empty array (works), one with `[7]` (fails), updates the empty one to `[7]` (fails), reads it back (still empty) and removes the slot.

## Expected behavior

The array takes the values sent: the new component's `Values` reads back `[7]`.

## Screenshots

None.

## Log Files

[syncarray-setfrom.log](syncarray-setfrom.log): the full log of the steps above, on a client with no mods, from start to the window being closed. Machine and account details are replaced with placeholders such as `<HOST>` and `<USER-ID-2>`; every other line is as the engine wrote it.

## Additional Context

In `SyncArray<T>.SetFrom`, the choice between appending a value and overwriting the element at the index is made by `Count < index`, which is never true because the index climbs one at a time and stops at `Count`; the first value past the end goes through the indexer, which reads the element before writing it. The fix is `Count <= index`.

Build 2026.12.15.39, Windows. ResoniteLink has no other way to put values into an array, so it cannot fill or grow any array member.

## Reporters

<!-- operator: your username or Discord handle -->
