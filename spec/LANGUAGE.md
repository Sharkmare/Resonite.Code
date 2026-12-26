# The Resonite Code language

Version 1. A Resonite Code file (`.rcode`) describes Resonite objects as text: the slot hierarchy, the components on each slot and the values of their members, dynamic variables, ProtoFlux graphs and reusable graph modules. One file can hold everything an object needs, and the checker holds it to a catalog of the engine's components and nodes before anything is built or saved.

- [Lexical rules](#lexical-rules)
- [Objects](#objects): slots, slot properties, components, members, values, references, externals
- [Dynamic variables](#dynamic-variables)
- [Graphs](#graphs): expressions, impulse chains, writes, drives, runs
- [Modules](#modules)
- [UI blocks](#ui-blocks)
- [What the checker reports](#what-the-checker-reports)
- [Grammar](#grammar)
- [Not in version 1](#not-in-version-1)

```rcode
// A door that slides open when its button is pressed.
object "Sliding Door" as door {
  space Door
  var Door/IsOpen: bool = false as is_open

  slot Panel as panel {
    BoxMesh as panel_mesh { Size = float3(1, 2, 0.05) }
    PBS_Metallic as panel_material { AlbedoColor = colorX(0.2, 0.5, 0.8, 1, sRGB) }
    MeshRenderer { Mesh = @panel_mesh; Materials = [@panel_material] }
    BoxCollider { Size = float3(1, 2, 0.05) }
  }

  slot "Toggle Button" as button {
    Position = float3(0.8, 1.2, 0)
    BoxCollider { Size = float3(0.1, 0.1, 0.05) }
    TouchButton as press
  }

  slot Logic {
    graph "Door Logic" {
      runs HostUser()

      when ButtonEvents(Button = @press).Pressed {
        $Door/IsOpen := !$Door/IsOpen
      }

      drive @panel.Position = ValueSmoothLerp<float3>(
        Input = $Door/IsOpen ? float3(-1.05, 1, 0) : float3(0, 1, 0),
        Speed = 6)
    }
  }
}
```

## Lexical rules

| Element | Form |
|---|---|
| Encoding | UTF-8. A byte order mark is refused. |
| Comment | `//` to the end of the line. |
| Statement end | A line break or `;`. A line break inside `(` `)` or `[` `]`, or after a binary operator, `=` or `,`, does not end a statement. |
| Identifier | A letter or `_`, then letters, digits and `_`. Case matters. |
| Name | An identifier, or a string. Slot and graph names with spaces are strings: `slot "Toggle Button"`. |
| String | `"..."` with the escapes `\"`, `\\`, `\n`, `\r`, `\t` and `\uXXXX`. |
| Number | `12`, `-3`, `0.5`, `1e-3`, `2.5E+2`. A number with no `.` and no exponent is an integer literal. A literal larger than any integer type or past the range of a double is refused. |
| Variable path | After `var`, `space` or `$`: letters, digits, `/`, `.`, `-` and `_`, as in `Door/IsOpen`. A path with any other character in it, a space included, is written as a string: `$"Door/Is Open"`. |
| Keywords | `object` `slot` `graph` `module` `external` `space` `var` `in` `out` `let` `when` `if` `else` `runs` `drive` `fire` `emit` `via` `as` `where` `index` `true` `false` `null` `impulse` |

## Objects

```
object <Name> [as <id>] {
  <object item>...
}
```

An object is one root slot. Its block holds, one per line, in any order:

| Item | Written | Meaning |
|---|---|---|
| slot property | `Position = float3(0, 1, 0)` | A property of the slot the block belongs to. |
| component | `<Type> [as <id>] [{ <member> = <value>... }]` | A component on this slot. |
| child slot | `slot <Name> [as <id>] [{ ... }]` | A child slot with the same kinds of items. |
| space | `space <Name> [as <id>]` | A `DynamicVariableSpace` named `<Name>`. |
| variable | `var <Path>: <Type> [= <value>] [as <id>]` | A dynamic variable component. See [Dynamic variables](#dynamic-variables). |
| graph | `graph <Name> [as <id>] { ... }` | A ProtoFlux graph placed on this slot. See [Graphs](#graphs). |
| external | `external <id>: <Type> = "<Slot/Path>" [where <Member> = <value>, ...] [index <N>]` | Only directly in an `object` block. Something the object points at and does not hold. |

Children keep the order they are written in.

### Slot properties

| Property | Value | Left out |
|---|---|---|
| `Position` | `float3`, local | `float3(0, 0, 0)` |
| `Rotation` | `floatQ(x, y, z, w)`, or `euler(x, y, z)` in degrees | unrotated |
| `Scale` | `float3`, or one number for all three axes | `1` |
| `Active` | `true` or `false` | `true` |
| `Persistent` | `true` or `false` | `true` |
| `Tag` | a string or `null` | `null` |
| `OrderOffset` | an integer | `0` |

The slot's name is the one on its `slot` or `object` line. These are the members `Slot` saves (`FrooxEngine.Slot`), less `ParentReference`, which the hierarchy sets.

### Components

The type is the engine's type name without its namespace, with its type arguments: `BoxCollider`, `ValueField<bool>`, `DynamicReferenceVariable<Slot>`. A nested component or type is named through its declaring types: `FieldDriveBase.Proxy<float3>`, `typeof(InteractionElement.ColorMode)`. An enum value is written by its name alone, whichever type it belongs to: `TintColorMode = Direct`. A member is set with `<Member> = <value>`; members are separated by line breaks or `;`. A member left out keeps the value the component has when the engine creates it.

### Values

| Value | Written |
|---|---|
| boolean | `true`, `false` |
| integer, float, double | a number inside the type's range. One the type holds only rounded, such as `16777217` or `1e-50` in a float, is taken with the warning `rounded-number`; `0.1` is rounded as usual and not warned about. `-0.0` is negative zero and `-0` is zero. Infinity and NaN have no text form. |
| string, Uri | a string |
| vector | `float2(x, y)`, `float3(x, y, z)`, `float4(x, y, z, w)`, and the same for `int`, `uint`, `long`, `ulong`, `double`, `bool`, `byte`, `short` and the other element types: `int3(1, 2, 3)`, `bool2(true, false)` |
| quaternion | `floatQ(x, y, z, w)`, `doubleQ(...)`, or `euler(x, y, z)` in degrees for either |
| colour | `colorX(r, g, b, a, <profile>)` with the profile `Linear`, `sRGB` or `sRGBAlpha` written out; `color(r, g, b, a)` |
| enum | the value's name as an identifier: `Mode = Active`. A flags value is several names joined by `|`: `Flags = A | B`. |
| null | `null`, for a nullable value, a string or a reference |
| list, array | `[a, b, c]`: the whole list, replacing what the component had |
| keyframes | an array of `LinearKey<T>` takes `[key(time, value), ...]`, of `CurveKey<T>` `[key(time, value, leftTangent, rightTangent), ...]`, the parts `SyncLinear` and `SyncCurve` save |
| points | an array of `StripePoint` takes `[StripePoint(position, rotation, width), ...]`, of `TubePoint` `[TubePoint(position, radius), ...]`: the parts each saves (`StripeMesh.Points`, `TubeMesh.Points`). ResoniteLink has no array of either, so a push refuses them; a saved record carries them. |
| type | `typeof(float3)`, `typeof(ValueField<int>)`, or `null` |
| structure | `{ Member = value; Other = value }`: the members of a structure the component holds (`ValueGradientDriver<float>.Points` holds `{ Position = 0; Value = 1 }`). A list of structures is `[{ ... }, { ... }]`. A member left out keeps its default. |
| playback | `{ Play = true; Loop = true; Position = 0; Speed = 1 }`: a `SyncPlayback` (`Animator._playback`). `Position` is in seconds, held between 0 and the clip's length (`SyncPlayback.Position`), so a player with no clip reads 0. A playing playback's position moves on with world time, so it is the position at the moment the value is written. A member left out keeps its default (stopped, no loop, 0, speed 1). |
| dictionary | `{ key: value, key: value }`: a key of the dictionary's key type (an enum name, a number, a string), each value as the dictionary's elements take it: `Bones = { Hips: @hips, Spine: @spine }` |
| delegate | `@id.Method`: a `[SyncMethod]` of a component of the object whose parameters are the delegate's (`Pressed = @arrow.OnBakeMesh`), or `null`. A list of delegates is `[@a.M, @b.N]`. |
| reference | see below |

Four member kinds are not written, each for a reason in the engine, and a member of one gives `unsupported-member`:

- A link target (`LinkTarget`, as a tool's `_equipLink`) holds nothing: it is the empty element a link attaches to.
- A `SyncVar` is held only by `MissingComponent`, the stand-in for a component that failed to load.
- A `SyncTime` saves `CurrentTime` and counts on from it after a load. Its 13 holders are all run-time timestamps (`LastOpened`, `RevertTime`, a camera's timer start), and ResoniteLink has no writer for it.
- A bag (`SyncBag`): the 7 the engine has are per-user override lists (`ValueUserOverride<T>._overrides` and its kin), keyed by users of one session, and a user does not carry over into another.

Inside a structure or dictionary, entries are separated by line breaks, `;` or `,`; inside a list `[ ]` a line break does not separate, so a list of structures over several lines puts its commas between the structures and may put line breaks inside them.

### References

| Written | Means |
|---|---|
| `@id` | The slot or component named `as id` in this object, or an external. |
| `@id.Member` | A member of that component, or a slot property of that slot: `@is_open.Value`, `@panel.Position`. |
| `@id.Member.Inner` | A member inside a member that is a structure of its own. |
| `@id.List[N]` | Element `N` (from 0) of a list of fields, a field of its own: `@body.BlendShapeWeights[1]` is the second blendshape weight, and a drive or a graph can target it. The checker refuses `N` past the end only when the object writes the list (`BlendShapeWeights = [0, 0]`); an engine-sized list such as a renderer's weights has no length the text knows, so any `N` passes and a push waits for the element to exist. |
| `@id.List[N].Member` | A member of element `N` (from 0) of a list of structures: `@button.ColorDrivers[0].NormalColor`. The object writes that list, and `N` is one of the elements it writes, because the engine makes an element only when the list is written. |
| `null` | No reference. |

An id is an identifier. It names one slot, component, space, variable, external or graph in its object, and ids are unique in an object. References inside one object survive saving, spawning and duplicating, because the engine remaps everything under one root together. A text has no way to write a session's RefID: an element outside the object is reached through an `external`, a dynamic variable or a node that finds it at run time.

### Externals

```
external ui_material: UI_UnlitMaterial = "Root/Assets/Materials"
external header_sprite: SpriteProvider = "Root" where FixedSize = 8
external second_font: FontChain = "Root/Assets" index 2
```

An element the object uses and does not make: a shared material, a font, a slot of the world. The path runs from the world root; `<Type>` is a component type or `Slot`. `where` narrows the components of that type on the slot to those holding those values, and `index` picks the N-th of what is left, counted from 1 in the slot's order. Whatever builds or spawns the object finds each external first and stops if one is missing.

## Dynamic variables

```
space Door
var Door/IsOpen: bool = false as is_open
var Door/Target: Slot = @panel
```

`space <Name>` is a `DynamicVariableSpace` with `SpaceName` set to `<Name>`. `var <Path>: <Type> [= <value>]` is a `DynamicValueVariable<Type>` when the type is a value type (a primitive, a vector, a colour, a string, an enum) and a `DynamicReferenceVariable<Type>` otherwise, with `VariableName` set to the path and `Value` or `Reference` to the value.

A path is `<Space>/<Name>` or `<Name>`. The engine (`DynamicVariableHelper.ParsePath`) splits it at the first `/` and accepts a part only when every character is a letter, a digit, a space, `-`, `.` or `_` (`DynamicVariableHelper.IsValidName`); any other symbol or punctuation, a second `/` included, makes the variable bind to nothing. The checker refuses such a path.

In a graph, `$<Path>` reads a variable and `$<Path> := <value>` writes it. When the object declares the variable, its type is known; otherwise the type is written: `$(Game/Score: int)`.

## Graphs

```
graph <Name> [as <id>] {
  <graph item>...
}
```

A graph is a set of ProtoFlux nodes. A graph block inside a slot is placed on that slot; one at the top of a file is placed by whatever builds it. The items:

| Item | Written | Meaning |
|---|---|---|
| runner | `runs <expression>` | The user who runs the graph's self-firing nodes. See [runs](#runs). |
| input | `in <name>: <Type>` | An element the graph needs and does not hold, linked by whoever places it. Read as `@name`. |
| named node | `let <name> = <expression>` | The node the expression stands for gets a name. Every later `name` is that one node. |
| impulse chain | `when <expression>.<Output> { <step>... }` | What an impulse output of an entry node fires. |
| drive | `drive <reference> = <expression>` | The expression drives the field. |

### Expressions

| Written | Node |
|---|---|
| `Type(Port = value, ...)` | A node of that type with those inputs wired. `Type<T>(...)` for a generic node. A member of the node itself, such as `Value` of `ValueInput<T>`, is set the same way, with a constant or `@id`. |
| `name`, `name.Output` | A named node, or one of its outputs. |
| `Module(input = value, ...)`, `.output` | A use of a [module](#modules). |
| literal | A constant input node of the type of the port that reads it. |
| `@id`, `@id.Member` | A reference to an element of the object, or to a graph input. |
| `$Path`, `$(Path: Type)` | Reads a dynamic variable. |
| `!a`, `-a` | Not, negate. |
| `a * b`, `a / b`, `a % b` | Multiply, divide, remainder. |
| `a + b`, `a - b` | Add, subtract. `+` on strings concatenates. |
| `a < b`, `a <= b`, `a > b`, `a >= b` | Comparisons. |
| `a == b`, `a != b` | Equality. |
| `a && b`, `a \|\| b` | And, or. |
| `c ? a : b` | Conditional. |
| `(a)` | Grouping. |

Precedence runs from the bottom of this table (lowest) to the top; binary operators of one row group from the left. Every expression is a node, or a node's output, and an expression read in two places is two nodes unless it is named with `let`.

### Types and operators

Every expression has the type the engine would give it: a literal its own (`3` is an `int`, `0.5` a `float`), a node its output's, `$Path` the variable's declared type, `@id.Member` the member's, `@id` the element itself.

An operator stands for one engine node, chosen the way the editor's overload search chooses (`NodeOverloadHelper.RankOverload` in `ProtoFlux.Core`). The operator names an overload group, and of the group's nodes whose inputs take the operands, the one whose input types rank lowest wins:

| Operator | Overload group | Inputs |
|---|---|---|
| `+` `-` `*` `/` `%` | `Core.Operators.Add`, `Sub`, `Mul`, `Div`, `Mod` | `A`, `B` |
| `-a`, `!a` | `Core.Operators.Negate`, `NOT` | the node's one input |
| `<` `<=` `>` `>=` | `Core.Operators.LessThan`, `LessOrEqual`, `GreaterThan`, `GreaterOrEqual` | `A`, `B` |
| `==`, `!=` | `Core.Equals`, `Core.NotEquals` | `A`, `B` |
| `&&`, `\|\|` | `Core.Operators.AND`, `OR` | `A`, `B` |
| `c ? a : b` | `Core.Conditional` | `Condition`, `OnTrue`, `OnFalse` |

An input takes a value of its own type, or a primitive it widens without loss in the engine's ranking (an `int` into a `float`, a `uint` into a `long`). A generic input binds its type argument to the operand and must meet the node's constraint (`unmanaged`, `struct`, `class`) and the types its `IsValidGenericType` allows. So `float3(1, 2, 3) * 2` is `Mul_Float3_Float`, `$Count + 2.5` is `ValueAdd<float>`, `"a" + "b"` is `ConcatenateString`, `@a == @b` is `ObjectEquals<Slot>`, and `true + true` is refused: `ValueAdd<T>` does not take `bool`. A literal beside a typed operand takes that operand's type when it fits it, as the constant node the engine puts on a port takes the port's type. On its own an integer literal is an `int`, `long` or `ulong`, and a number with a `.` or an exponent a `float` or `double`, the first that holds it.

A value given to a node input, a write or a drive must have the type of what it goes into, by the same rule.

### Impulse chains

```
when ButtonEvents(Button = @press).Pressed {
  if $Game/Running {
    StartAsyncTask() as wait {
      TaskStart {
        DelayUpdatesOrSecondsFloat(Duration = 3) {
          Next { $Game/Running := false }
        }
      }
    }
  } else {
    fire reset
  }
}
```

The entry is a node that fires by itself or from outside: an event, an update, a receiver. Each step in a chain is fired by the step's place:

| Step | Written | Meaning |
|---|---|---|
| node | `Type(...) [via <Operation>] [as <name>] [{ <Output> { <step>... }... }]` | The node is fired, through its first impulse input or the one `via` names (`*` is the node's own operation, see [CATALOG.md](CATALOG.md)). Each `<Output> { }` block lists what that impulse output fires. |
| write | `<target> := <expression>` | Writes a value: the target is a variable (`$Path`), a named store (`let count = StoredValue<int>()`), or a field (`@id.Member`). |
| branch | `if <expression> { ... } [else { ... }]` | An `If` node. |
| jump | `fire <name> [via <Operation>]` | Fires a node named elsewhere in the graph. |
| module output | `emit <Output>` | In a module, fires one of its impulse outputs. |

Steps listed one after another in a block are fired one after another: each continues from the previous one's `Next` output, or its only impulse output.

### Drives

`drive @id.Member = <expression>` drives one field of the object with the expression's value every update, through `ValueFieldDrive<T>`, `ObjectFieldDrive<T>` or `ReferenceDrive<T>` by the field's type. A field takes one driver.

### runs

A graph runs on every client in the session at once. A node that fires by itself must be told whose client runs it, and the engine falls back quietly when it is not:

| Nodes | Bound through | Unbound |
|---|---|---|
| change detectors (`FireOnTrue`, `FireOnFalse`, `FireOnValueChange<T>`, ...) | input `OnlyForUser` | under a user's root, only that user's client evaluates it; elsewhere every client does and they race (`FireOnChange.DetectChanges`) |
| per-frame nodes (`Update`, `SecondsTimer`, `UpdatesTimer`, `FireWhileTrue`, ...) | member `UpdatingUser` | falls back to the world's host (`UserUpdateBase`) |

`runs <expression>` names the user once, and every self-firing node of the graph that does not bind its own runner takes it. The catalog says which nodes fire by themselves and through which port. A graph with a self-firing node and no runner is refused.

For a worn avatar the runner is usually the wearer, `GetActiveUserSelf()`; for a held or spawned object, `AllocatingUser` with the host as fallback.

## Modules

```
module Snapped {
  in value: float
  in step: float
  out snapped: float = Round_Float(N = value / step) * step
}

module ScaleUser {
  in user: User
  in scale: float
  in seconds: float = 0.5
  in Trigger: impulse
  out Started: impulse
  out Finished: impulse

  when Trigger {
    SetUserScale(User = user, Scale = scale, Seconds = seconds) {
      Next { emit Started }
    }
  }
}
```

A module is a piece of graph with declared inputs and outputs, used like a node. ProtoFlux has no node of its own for it: each use is built as its own copy of the module's nodes.

| Item | Written | Meaning |
|---|---|---|
| data input | `in <name>: <Type> [= <default>]` | A value the use passes. With a default, the use may leave it out. `= unwired` leaves the port it feeds at the node's own default. |
| impulse input | `in <name>: impulse` | Fired by the use. `when <name> { }` lists what it fires. |
| data output | `out <name>: <Type> = <expression>` | Read at the use as `.name`. |
| impulse output | `out <name>: impulse` | Fired inside with `emit <name>`; at the use, a block `<name> { }`. |
| runner | `runs <expression>` | The module's own runner. A module without one takes its user's. |

A module's body is a graph body otherwise. A file may use the modules it declares and those of the module files given to the checker.

## UI blocks

A `ui` block writes a UIX user interface as text. It stands at the top of a file, beside `object`, or as an item of an object or a slot, and lowers to the JSON spec the UIX reader takes (`resonite-code ui lower FILE`), so the text and the JSON of the same interface give one record. `resonite-code ui print SPEC.json` writes a spec as text. A `ui` inside another `ui` is refused.

Inside an object the ui shares the object's id scope. An element id, outside a `repeat` template, names the element's component (`@gain.Value`) and `<id>_slot` names its slot (`@card_slot.Active`), so a graph in the object can read and drive them. An element id that the object already uses is `duplicate-id`, and an id of a ui element does not end in `_slot`. `UiSplice.Expand(source, writer)` replaces each nested ui by the slot item the caller's `UiFragmentWriter` makes of its lowered spec (a UIX writer, which this library does not reference), with a generated-id prefix `uiN_` that no name in the file starts with, and the expanded object checks and builds as any other.

```rcode
ui "Mixer Tabs" preset none {
  styles { label { textColor = "text"; preferredHeight = 32 } }
  canvas {
    size = [420, 500]
    vstack {
      spacing = 6
      slider as gain { value = 0.5 }
      button as save style label {
        label = "Save"
        press toggle @panel.slot.ActiveSelf
        press impulse "Saved" { target = @panel.slot }
      }
      panel as panel
      dropdown { options = ["Low", "Mid"]; bind @gain.Value }
    }
  }
}
```

- `ui <Name> [preset radiant|none] { ... }` holds an optional `styles { <sheet> { <key> = <value> ... } }` and one canvas.
- An element is `<type> [as <id>] [style <sheet> | style { ... }] [{ ... }]`. The type is a UIX element type (`canvas`, `panel`, `vstack`, `button`, `slider`, `tabs`, `repeat` and the rest, named by the UIX spec). An id is a name, or a string for a repeat template's `"row{i}"`.
- Inside an element, `<prop> = <value>` is a prop and a type word starts a child. A value is a number, a string, `true`, `false`, `null`, a list `[a, b]` or a block `{ name = value; ... }`: the values of the JSON spec, so a colour is a string such as `"#336699"` or `"yellow"`. In a style block `use = "sheet"` is the spec's `$use`.
- `bind @id.Member` binds the control's value to a member of the element `id` (`@id.slot.Member` to a member of its slot, such as `ActiveSelf`), declared earlier. `bind $Space/Name` binds a dynamic variable.
- `press` is the press action of a `button` or `checkbox`, one line per action: `press toggle @id.Member`, `press set @id.Member = value`, `press cycle @id.Member = [a, b]`, `press edit @id.Member { alpha = true }`, `press impulse "tag" { releasedTag = "Done"; target = @id.slot }`. Each lowers to an action of the spec, which the UIX writer attaches as `Button*` components (`Resonite.Code.Ui.PressActions`).
- `repeat` stamps its one child `count` times and keeps the spec's `{i}` tokens: `repeat { count = 3; var = "row" ... }`. A `press` or `bind` cannot name an element inside a repeat template.

The checker reports, for a ui block, `ui-structure` (not one canvas, a canvas that is not first, a repeat with an id, a live-build prop such as `parentId`), `ui-value` (a prop value the spec cannot hold, an unknown press option), `ui-placement` (a press on anything but a button or checkbox, a reference into a repeat template), `duplicate-id` and `undefined-reference`. Which props, types and style keys exist is the UIX reader's to say, and it reports them with the element's name; `UiSourceMap.ForProblem` finds the line. Given the reader's vocabulary file (`--vocabulary FILE` or `RESONITE_CODE_UI_VOCABULARY` for `ui lower`, `uiVocabulary` in the language server's initialization options) the checker reports `ui-vocabulary` for an unlisted type, prop, style key or value type, and `ui-placement` for a bind on a type that takes none.

## What the checker reports

The checker reads a file against a catalog (see [CATALOG.md](CATALOG.md)) and lists findings, each with a code, a severity, a position and a message. A file with an error finding is not built or saved.

| Code | Severity | Means |
|---|---|---|
| `syntax` | error | The text does not parse. |
| `unknown-component` | error | The catalog has no component of that name and type argument count. The message lists close names. |
| `unknown-type` | error | A type argument the catalog does not know. |
| `unknown-member` | error | The component has no member of that name. |
| `member-kind` | error | A value given to a reference member, a reference to a value member, a single value to a list. |
| `computed-member` | error | A member the engine computes, which a text cannot set. |
| `value-shape` | error | A literal of the wrong kind or shape for the member's type: text for a number, a `float2` for a `float3`, an enum name the enum does not have. |
| `unsupported-member` | error | A member of a kind the language does not write: a bag (`SyncBag`, keyed by the engine's own ids), a `SyncTime`, `SyncVar` or link target, an array of a structure type other than keyframes and points. |
| `slot-property` | error | A slot property that does not exist, or a value of the wrong shape for it. |
| `duplicate-id` | error | An id given twice in one object, or a member set twice on one component. |
| `undefined-reference` | error | `@id` names nothing in the object, `@id.Member` names no member, `@id.List[N]` is past the end of a list the object writes or the member is no list, or `@id.List[N].Member` names an element the object does not write or a member the element lacks. |
| `reference-type` | error | A reference to an element the member cannot hold, when the catalog says what both are. |
| `variable-path` | error | A variable path the engine would not bind. |
| `variable-twice` | error | Two variables of one object declare one path. |
| `unused-external` | warning | An external nothing refers to. |
| `drive-conflict` | error | Two drives onto one field. |
| `unknown-node` | error | The catalog has no node of that name. |
| `unknown-port` | error | A node or module use given an input it does not have. |
| `unknown-output` | error | `name.Output` or an impulse block naming an output the node does not have. |
| `unknown-operation` | error | `via` naming an impulse input the node does not have, or a node with no impulse input placed in a chain. |
| `undefined-name` | error | A name nothing in the graph defines. |
| `name-twice` | error | A name defined twice in one graph or module. |
| `missing-runner` | error | A graph with a self-firing node that has no runner, from `runs` or its own port. |
| `missing-input` | error | A module use that leaves out an input with no default. |
| `write-target` | error | A write to something that cannot be written. |
| `unused-input` | warning | A graph or module input nothing reads. |
| `emit-outside-module` | error | `emit` in a graph that is not a module, or of an output the module does not declare. |
| `type-mismatch` | error | A node input, a write or a drive given a value of a type it does not take. |
| `delegate-target` | error | A delegate given a method the component does not have, one whose parameters are not the delegate's, or something other than a component. |
| `unknown-operator` | error | An operator whose overload group has no node that takes its operands' types. |
| `type-argument` | error, warning | A component or node given a type argument its constraint (`ValueEquals<Slot>`: `unmanaged`) or its `validWhen` (`ValueField<Slot>`) refuses: an error. An object generic given a value type its value twin takes (`ObjectEquals<int>`): a warning. Each names the twin that takes the argument as `close:`. |
| `rounded-number` | warning | An integer a float or double cannot hold exactly, or a number that is not zero and rounds to it. |
| `decimal-cast` | warning | A constant that is infinity, NaN or past the range of a decimal is cast to one, where the engine throws. |
| `engine-adds` | warning | A slot will hold a component the text leaves out, because the engine adds it when it attaches another (the component's `attaches` in the catalog). For one added when missing (`Button` adds a `RectTransform`): written before the component, no finding; left out, or written after it (then a second one), a warning. For one always added (`Canvas` adds its own `BoxCollider`), and one added on a condition the engine checks then (`Mask` adds an `Image` when the slot has no graphic), a warning naming it. |
| `ui-structure` | error | A ui block without one canvas first, a repeat with an id, or a prop that belongs to a live build. |
| `ui-value` | error | A ui prop value the spec cannot hold, or a press option the action does not take. |
| `ui-vocabulary` | error | A type, prop, style key or value type the UIX vocabulary file does not list. |
| `ui-placement` | error | A press on an element that is not a button or checkbox, or a reference into a repeat template. |

## Grammar

```
file          = { object | ui | graph | module } ;
object        = "object" name [ "as" ident ] "{" { object-item } "}" ;
object-item   = external | slot-item ;
slot-item     = property | component | slot | space | var | graph | ui ;
property      = ident "=" value ;
component     = type [ "as" ident ] [ "{" { ident "=" value } "}" ] ;
slot          = "slot" name [ "as" ident ] [ "{" { slot-item } "}" ] ;
space         = "space" path [ "as" ident ] ;
var           = "var" path ":" type [ "=" value ] [ "as" ident ] ;
external      = "external" ident ":" type "=" string
                [ "where" ident "=" value { "," ident "=" value } ] [ "index" integer ] ;
graph         = "graph" name [ "as" ident ] "{" { graph-item } "}" ;
ui            = "ui" name [ "preset" ( "radiant" | "none" ) ] "{" [ styles ] ui-element "}" ;
styles        = "styles" "{" { name "{" { ident "=" value } "}" } "}" ;
ui-element    = ident [ "as" ( ident | string ) ] [ "style" ( name | "{" { ident "=" value } "}" ) ]
                [ "{" { ident "=" value | "bind" ( reference | variable ) | "press" press | ui-element } "}" ] ;
press         = "toggle" reference | "set" reference "=" value | "cycle" reference "=" list
              | "edit" reference [ block ] | "impulse" [ string ] [ block ] ;
module        = "module" ident "{" { graph-item | module-port } "}" ;
graph-item    = "runs" expr | "in" ident ":" type [ "=" ( expr | "unwired" ) ]
              | "let" ident "=" expr | "when" expr "{" { step } "}"
              | "drive" reference "=" expr ;
module-port   = "out" ident ":" ( "impulse" | type "=" expr ) ;
step          = node-step | write | "if" expr block [ "else" ( block | if-step ) ]
              | "fire" ident [ "via" operation ] | "emit" ident ;
node-step     = call [ "via" operation ] [ "as" ident ] [ "{" { ident block } "}" ] ;
operation     = ident | "*" ;
write         = ( variable | ident | reference ) ":=" expr ;
block         = "{" { step } "}" ;
expr          = conditional ;
conditional   = or [ "?" expr ":" expr ] ;
or            = and { "||" and } ;   and = equality { "&&" equality } ;
equality      = compare { ( "==" | "!=" ) compare } ;
compare       = sum { ( "<" | "<=" | ">" | ">=" ) sum } ;
sum           = product { ( "+" | "-" ) product } ;
product       = unary { ( "*" | "/" | "%" ) unary } ;
unary         = ( "!" | "-" ) unary | postfix ;
postfix       = primary { "." ident } ;
primary       = literal | call | ident | reference | variable | "(" expr ")" | list | typeof | block ;
typeof        = "typeof" "(" type ")" ;
block         = "{" { entry [ "," | ";" | line-end ] } "}" ;
entry         = ident "=" expr | unary ":" expr ;
call          = type "(" [ arg { "," arg } ] ")" ;
arg           = ident "=" expr | expr ;
value         = expr ;
reference     = "@" ident { "." ident } ;
variable      = "$" ( path | "(" path ":" type ")" ) ;
type          = ident { "." ident } [ "<" type { "," type } ">" ] [ "?" ] ;
name          = ident | string ;
path          = path-char { path-char } | string ;   path-char = letter | digit | "/" | "." | "-" | "_" ;
```

A positional argument is allowed only in a value constructor (`float3(1, 2, 3)`); node and module inputs are always named.

## Not in version 1

These are planned and refused by the checker until they land (code `unsupported-member` or `syntax`):

- reading a graph back as text from a saved record (a live session reads back already).
