# Catalog format

The checker reads a Resonite Code file against a catalog: the types, components and ProtoFlux nodes of one engine build. The catalog is JSON. This repository ships no catalog of the engine: it is generated from a Resonite install (planned, see [ROADMAP.md](../ROADMAP.md)), and [fixtures/catalog/test-catalog.json](../fixtures/catalog/test-catalog.json) is a small hand-written one for the tests.

```json
{
  "format": "resonite-code-catalog",
  "formatVersion": 1,
  "engineVersion": "2026.12.15.39",
  "types": { "<name>": TYPE },
  "componentBase": { "members": { "<member>": MEMBER } },
  "components": { "<name>": COMPONENT },
  "nodes": { "<name>": NODE }
}
```

A reader refuses a file whose `format` is not `resonite-code-catalog` or whose `formatVersion` it does not know.

## Names

Every key is the name a text writes: the engine's type name without its namespace. A generic type is keyed by its name and its type parameters, `ValueField<T>`, and a text uses it with arguments, `ValueField<bool>`. A parameter stands for its argument wherever the entry names it, alone (`"type": "T"`) or inside another name (`"target": "IField<T>"`).

## TYPE

| Key | Value |
|---|---|
| `kind` | `value` (a primitive, vector, quaternion, colour, string or Uri), `enum`, or `reference` (anything a reference points at). |
| `encoded` | The name the engine writes for the type in a saved record: `float3` for an engine primitive, `[Assembly]Namespace.Name` otherwise (`TypeManager.EncodeType`). |
| `values` | For an enum, the names of its values in order. |
| `flags` | For an enum, `true` when the engine reads it as flags. |

A value type's literal shape follows from its name: `float3` takes `float3(x, y, z)`, `colorX` takes `colorX(r, g, b, a, profile)`. A type name ending in `?` is the nullable form of the type before it and takes `null` too.

## COMPONENT

| Key | Value |
|---|---|
| `encoded` | The engine's name for the type, without type arguments: `[FrooxEngine]FrooxEngine.ValueField`. A saved record writes `Name<arg,arg>` with each argument's own encoded name, separated by `,` alone (`ReflectionExtensions.FormatType`). |
| `typeParameters` | The parameter names of a generic component, in order. |
| `version` | The component's `Worker.Version` when above 0. A saved record lists it under `TypeVersions`; a record that leaves it out is loaded as version 0 and migrated. |
| `implements` | The interfaces and base types a reference may ask for: `IAssetProvider<Mesh>`, `IButton`. |
| `members` | Every saved member, by the name the engine saves it under. |
| `complete` | `true` when `members` lists every member. Informational. |

`componentBase.members` are the members every component has (`persistent`, `UpdateOrder`, `Enabled`, from `ComponentBase<C>`). They are merged into each component's members.

## MEMBER

| `kind` | Engine type | Other keys |
|---|---|---|
| `field` | `Sync<T>` | `type` |
| `reference` | `SyncRef<T>`, `AssetRef<T>`, `RelayRef<T>` | `target`: what it points at |
| `drive` | `FieldDrive<T>` | `type`: the driven field's value type |
| `list` | `SyncFieldList<T>` | `type`: the element type |
| `referenceList` | `SyncRefList<T>`, `SyncAssetList<T>` | `target`: what each element points at |
| `array` | `SyncArray<T>` | `type` |
| `delegate` | `SyncDelegate<T>` | |
| `dictionary` | `SyncDictionary<K, V>` | |
| `struct` | a member that is a structure of its own (`UserRef`) | |
| `type` | `SyncType` | |
| `computed` | `RawOutput<T>` and other values the engine computes | |

A reference `target` is checked when it is `Slot`, `User`, `IField<T>` or `IValue<T>`, or a name some component of the catalog has as its key or in `implements`. Any other target is taken on trust.

## NODE

| Key | Value |
|---|---|
| `typeParameters` | As for a component. |
| `inputs` | Data inputs, name to type. |
| `references` | Ports that point at an element instead of reading a value (`GlobalRef<T>`), name to type. |
| `outputs` | Data outputs, name to type. `*` is the node's own value, for a node that is a function. |
| `operations` | Impulse inputs. `*` is the node's own operation, used when a step names no `via`. |
| `impulseOutputs` | Impulse outputs, in order. |
| `fires` | For a node that fires by itself: `{ "by": "change" | "update", "runner": "<port>" }`, the port that names whose client runs it. |
| `variable` | `true` for a node that holds a value a write can target (`StoredValue<T>`, `LocalValue<T>`). |
