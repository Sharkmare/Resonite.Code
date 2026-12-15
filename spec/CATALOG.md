# Catalog format

The checker reads a Resonite Code file against a catalog: the types, components and ProtoFlux nodes of one engine build. The catalog is JSON. This repository ships no catalog of the engine: `resonite-code catalog` generates one from a Resonite install (see [Generating a catalog](#generating-a-catalog)), and [fixtures/catalog/test-catalog.json](../fixtures/catalog/test-catalog.json) is a small hand-written one for the tests.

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

Every key is the name a text writes: the engine's type name without its namespace. A nested type, component or entry of `types`, is named through its declaring types (`InteractionElement.ColorMode`, `GaussianSplatTool.BoxInterface`, `FieldDriveBase.Proxy<T>`), because a dozen components each declare their own `Mode` and a dozen ProtoFlux nodes their own `Proxy`; the generator reports any name two types would still share. A nested generic type takes its declaring type's parameters, every one last (`AddRemoveListElement.Mode<T>`). A generic type is keyed by its name and its type parameters, `ValueField<T>`, and a text uses it with arguments, `ValueField<bool>`. A parameter stands for its argument wherever the entry names it, alone (`"type": "T"`) or inside another name (`"target": "IField<T>"`).

## TYPE

| Key | Value |
|---|---|
| `kind` | `value` (a primitive, vector, quaternion, colour, string or Uri), `enum`, or `reference` (anything a reference points at). |
| `encoded` | The name the engine writes for the type in a saved record: `float3` for an engine primitive, `[Assembly]Namespace.Name` otherwise (`TypeManager.EncodeType`). |
| `values` | For an enum, the names of its values in order. |
| `flags` | For an enum, `true` when the engine reads it as flags. |
| `typeParameters` | For a generic type, its parameters: `IValue<T>` has `["T"]`, and its `encoded` name has no arguments. A writer encodes `IValue<float>` from it, as a global port's companion `GlobalReference<IValue<float>>` needs. |

A value type's literal shape follows from its name: `float3` takes `float3(x, y, z)`, `colorX` takes `colorX(r, g, b, a, profile)`. A type name ending in `?` is the nullable form of the type before it and takes `null` too.

## COMPONENT

| Key | Value |
|---|---|
| `encoded` | The engine's name for the type, without type arguments: `[FrooxEngine]FrooxEngine.ValueField`. A saved record writes `Name<arg,arg>` with each argument's own encoded name, separated by `,` alone (`ReflectionExtensions.FormatType`). |
| `typeParameters` | The parameter names of a generic component, in order. |
| `typeConstraints` | As for a node: type parameter to `unmanaged`, `struct` or `class` (`ReferenceField<T>`: `class`). Interface constraints are not listed. |
| `validTypes`, `validWhen` | As for a node. `ValueField<T>`, `ValueCopy<T>` and `DynamicValueVariable<T>` carry `validWhen`. |
| `version` | The component's `Worker.Version` when above 0. A saved record lists it under `TypeVersions`; a record that leaves it out is loaded as version 0 and migrated. |
| `implements` | The interfaces and base types a reference may ask for: `IAssetProvider<Mesh>`, `IButton`. |
| `members` | Every member, by the name the engine saves it under (the field name, or its `NameOverride`, with a trailing `_Field` dropped: `WorkerInitializer`). |
| `complete` | `true` when `members` lists every member. A generated catalog marks every component complete. |
| `attaches` | The components the engine adds to the component's own slot when it attaches it, each `{ "component": name, "when": ... }`: `missing` (added unless the slot has one, `GetComponentOrAttach`), `always` (`AttachComponent`) or `conditional` (behind a condition, a filter, or a lambda that may run later). The generator reads it from the IL of `OnAttach`, `OnAwake` and `OnStart`, following `base` calls and the component's own methods; a lifecycle override that does not call `base` drops what its base would add. |

`componentBase.members` are the members every component has (`persistent`, `UpdateOrder`, `Enabled`, from `ComponentBase<C>`). They are merged into each component's members.

## MEMBER

| `kind` | Engine type | Other keys |
|---|---|---|
| `field` | `Sync<T>` and any other `SyncField<T>` | `type` |
| `reference` | `SyncRef<T>` and what derives from it: `AssetRef<A>` (`target` `IAssetProvider<A>`), `RelayRef<T>`, the link references | `target`: what it points at |
| `drive` | `FieldDrive<T>`, `DriveRef<T>` | `type`: the driven field's value type (`FieldDrive`); or `target`: the driven element (`DriveRef`) |
| `list` | `SyncFieldList<T>` | `type`: the element type |
| `referenceList` | `SyncRefList<T>`, `SyncAssetList<A>`, `AutoSyncRefList<T>`, `SyncRelayList<T>` | `target`: what each element points at |
| `array` | `SyncArray<T>`, `RawArray<T>`, and `SyncLinear<T>` and `SyncCurve<T>` of keyframes | `type`: the element type (`float3`, `LinearKey<float>`) |
| `delegate`, `delegateList` | `SyncDelegate<T>`, `SyncDelegateList<T>` | `type`: the delegate type; `signature`: its parameters, `(A,B)`, with `->R` for a return value |
| `dictionary` | `SyncDictionary<K, V>` | `keyType`; `value`: each element, as a member entry with no name |
| `bag` | `SyncBag<T>` and other `SyncBagBase` | `value` |
| `struct` | a member that is a structure of its own (`UserRef` and other `SyncObject`s), or a `SyncTime`, `SyncVar` or `LinkTarget` | `type`: the `syncObjects` key of a `SyncObject`; none for the others |
| `playback` | a `SyncPlayback` (`Animator._playback`, `AudioClipPlayer.playback`) | none: its members are fixed, `Play` and `Loop` (`bool`), `Position` and `Speed` (`float`), from `SyncPlayback.InternalSave`, which also saves `MaxError` and `MaxDeviation`: the catalog leaves them out, so a written playback keeps `DEFAULT_MAX_ERROR` (5) |
| `structList` | `SyncList<T>` | `value`: each element |
| `type`, `typeList` | `SyncType`, `SyncTypeList` | |
| `computed` | `RawOutput<T>` | |

A component lists under `methods` its `[SyncMethod]` methods, the ones a delegate can name: name to the signatures of its overloads, written as a delegate's `signature` is.

## SYNC OBJECT

`syncObjects` holds the structures members are made of, keyed by their declaring types and name with every generic argument last (`ValueGradientDriver.Point<T>`, `ValueOverrideBase.Override<T>`), because nested structures of different components share short names. Each has `typeParameters` and `members`, read the way a component's are. A struct member's `type` names one with the component's type arguments in place: `ValueGradientDriver.Point<T>` in `ValueGradientDriver<T>`.

A member the engine marks `[NonPersistent]` carries `"nonPersistent": true`: it is part of the component but a saved record leaves it out (`Worker.Save`).

A reference `target` is checked when it is `Slot`, `User`, `IField<T>` or `IValue<T>`, or a name some component of the catalog has as its key or in `implements`. Any other target is taken on trust.

## NODE

| Key | Value |
|---|---|
| `encoded` | The engine's name for the node's component, without type arguments: `[ProtoFluxBindings]FrooxEngine.ProtoFlux.Runtimes.Execution.Nodes.If`. |
| `typeParameters` | As for a component. |
| `inputs` | Data inputs, name to type. |
| `references` | Ports that point at an element instead of reading a value (`GlobalRef<T>`, `Reference<T>`), name to type. |
| `globals` | The references that are `GlobalRef<T>`, by name: the node component holds them as `SyncRef<IGlobalValueProxy<T>>`, filled by a `GlobalReference<T>` or `GlobalValue<T>` beside it (`ElementSource<T>.Source`, `DynamicVariableValueInput<T>.VariableName`). Any other reference points at another node (`ValueWrite<T>.Variable`). |
| `outputs` | Data outputs, name to type. `*` is the node's own value, for a node that is a function. |
| `operations` | Impulse inputs. `*` is the node's own operation, used when a step names no `via`. |
| `impulseOutputs` | Impulse outputs, in order. |
| `fires` | For a node that fires by itself: `{ "by": "change" | "update", "runner": "<port>" }`, the port that names whose client runs it. |
| `variable` | `true` for a node that holds a value a write can target: it implements `IVariable<C, T>` (`StoredValue<T>`, `LocalValue<T>`, the data model stores). |
| `overload` | The overload group of the runtime node's `NodeOverloadAttribute` (`Core.Operators.Add`), which an operator is resolved among. |
| `typeConstraints` | Type parameter to `unmanaged`, `struct` or `class`, the constraints the overload search tests. |
| `validTypes` | For a generic node whose `IsValidGenericType` is one `Coder<T>` capability (`ValueAdd<T>`: `Coder<T>.SupportsAddSub`), the type arguments that have it, read from the `Coder<T>` static constructor in `Elements.Core`. |
| `validWhen` | `IsEnginePrimitive`, for a generic of one parameter whose `IsValidGenericType` is `Coder<T>.IsEnginePrimitive`: the type argument must be one a field can hold (a value, an enum, `string`, or a nullable of them). Its types are open, every enum among them, so they are not listed. A load drops a type that fails it (`LoadControl`) and making one throws (`WorkerHelper<T>`). |
| `members` | The node component's own members that are not ports, as for a component: `Value` of `ValueInput<T>`. |
| `inputLists`, `outputLists` | Ports that take any number of connections (`InputList`, `OutputList`), name to element type. Version 1 of the language does not write them. |
| `impulseLists`, `operationLists`, `referenceLists` | The same for impulse outputs, operations and global references, by name. |

A node's ports are read from the runtime node the component wraps (`ProtoFlux.Runtimes.Execution.Nodes.If` for `FrooxEngine.ProtoFlux.Runtimes.Execution.Nodes.If`), the way `NodeMetadataHelper.GetMetadata` reads them: public fields from the base type down, then the node's own output (`IOutput<T>`) and operation (`ISyncOperation`, `IAsyncOperation`). A node fires by itself when it derives from `FireOnChange` (by change, runner `OnlyForUser`) or `UserUpdateBase` (by update, runner `UpdatingUser`).

## Generating a catalog

```powershell
resonite-code catalog [--resonite DIRECTORY] [--out CATALOG.json]
```

The generator opens the install at `--resonite`, else at the `RESONITE_PATH` environment variable when it is set, else at Steam's default folder, and loads every assembly the engine treats as a data model assembly (`DataModelAssemblyAttribute`) as metadata: no engine code runs. Every concrete component goes into `components`, every ProtoFlux node component into `nodes`, and every type a member or port names into `types`. `engineVersion` is the install's `Build.version`.

On standard error it reports what it could not place: a name two types share (the first, in order of full name, keeps it), a type the engine does not encode (written with an empty `encoded`: `IVariable<C,T>` of ProtoFlux.Core is one), a member of no known kind, a node with no runtime type, and a generic component or node whose `IsValidGenericType` is not one `Coder<T>` property of its one parameter (written without `validTypes` or `validWhen`). For the build of 2026.12.15.39 that is 4 shared names, 10 unencoded types and 85 validity rules not read, out of 1677 components, 6387 nodes, 821 types (62 of them generic) and 134 sync objects; 1943 nodes carry an `overload`.

`validTypes` is read from IL: the `Coder<T>` static constructor is a switch on `typeof(T).Name`, each case setting the delegates (`_add`, `_sub`) a capability getter tests (`SupportsAddSub` is `_add != null && _sub != null`).
