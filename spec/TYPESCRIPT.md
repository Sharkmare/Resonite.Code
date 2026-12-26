# Resonite Code in TypeScript

A strict subset of TypeScript that turns into Resonite Code. `resonite-code transpile FILE.ts` writes the `.rcode` text and checks it with the same checker as any `.rcode` file, so every language shares one backend: a TypeScript file holds exactly when the Resonite Code it gives holds.

The parser is our own and reads TypeScript syntax; no TypeScript compiler is involved, and nothing type-checks the TypeScript itself. Types matter where Resonite Code writes them: a variable's type, a generic node's type argument, a module input.

```ts
// A door that slides open when its button is pressed.
const door = object("Sliding Door");
door.space("Door");
const is_open = door.variable<bool>("Door/IsOpen", false);

const panel = door.slot("Panel");
const panel_mesh = panel.add(BoxMesh, { Size: float3(1, 2, 0.05) });
const panel_material = panel.add(PBS_Metallic, { AlbedoColor: colorX(0.2, 0.5, 0.8, 1, sRGB) });
panel.add(MeshRenderer, { Mesh: panel_mesh, Materials: [panel_material] });
panel.add(BoxCollider, { Size: float3(1, 2, 0.05) });

const button = door.slot("Toggle Button", { Position: float3(0.8, 1.2, 0) });
button.add(BoxCollider, { Size: float3(0.1, 0.1, 0.05) });
const press = button.add(TouchButton);

door.slot("Logic").graph("Door Logic", () => {
  runs(HostUser());

  when(ButtonEvents({ Button: press }).Pressed, () => {
    $["Door/IsOpen"] = !$["Door/IsOpen"];
  });

  drive(panel.Position, ValueSmoothLerp<float3>({
    Input: $["Door/IsOpen"] ? float3(-1.05, 1, 0) : float3(0, 1, 0),
    Speed: 6,
  }));
});
```

That is [examples/typescript/sliding_door.ts](../examples/typescript/sliding_door.ts), the twin of [examples/sliding_door.rcode](../examples/sliding_door.rcode); it builds the same object and the same graph.

## Objects

Objects are written flat, one statement per thing, each added to an object or slot named above it. A `const` gives the thing its id: the name of the const is the `as` id of Resonite Code, and every id is a top-level const, so TypeScript's scoping and Resonite Code's object-wide ids agree.

| Resonite Code | TypeScript |
|---|---|
| `object N as id { }` | `const id = object("N")`, slot properties as a second argument: `object("N", { Scale: 2 })` |
| `slot N as id { }` | `const id = parent.slot("N")`, or `parent.slot("N", { Position: float3(0, 1, 0) })` |
| slot property | the properties object of `object` or `slot`, or `id.Position = float3(...)` |
| `T as id { M = v }` | `const id = parent.add(T, { M: v })`; a generic component is `parent.add(ValueField<int>, { ... })` |
| `space N as id` | `parent.space("N")` |
| `var P: T = v as id` | `const id = parent.variable<T>("P", v)` |
| `external id: T = "Path" where M = v index 2` | `const id = object.external(T, "Path", { M: v }, 2)`; only on the object itself |
| `graph N as id { }` | `parent.graph("N", () => { ... })`, or `graph("N", () => { ... })` at the top of the file |

A chained `parent.slot("Logic").graph(...)` adds a slot with no id. Children and components keep the order of the statements, which is the order the `.rcode` writes them in.

## Values

| Resonite Code | TypeScript |
|---|---|
| `@id`, `@id.Member`, `@id.Member.Inner` | `id`, `id.Member`, `id.Member.Inner`: an id of the object |
| `@id.List[N].Member` | `id.List[N].Member`: N a whole number literal, on a reference only; a graph reads a list with a node |
| delegate `@arrow.OnBakeMesh` | `arrow.OnBakeMesh` |
| `float3(1, 2, 3)`, `colorX(...)`, `key(0, 1)`, `euler(...)` | the same call, arguments by position |
| structure `{ A = 1; B = 2 }` | `{ A: 1, B: 2 }` |
| dictionary `{ Hips: @hips }` | `new Map([[Hips, hips]])` |
| list `[a, b]` | `[a, b]` |
| `typeof(T)` | `typeof T`, `typeof ValueField<int>` |
| nested type `FieldDriveBase.Proxy<float3>` | the same dotted name, as a component type or after `typeof` |
| enum, flags | the bare name, `A \| B` (in a value only) |
| `null` | `null` |
| strings | `"..."`, `'...'`, or a template literal with no substitution |
| numbers | any TypeScript number but a bigint: `0x1F` is `31`, `1_000` is `1000`, `.5` is `0.5`; digits are passed on as written, so an integer above 2^53 keeps every one |

TypeScript has no separate reference syntax, so a name that is not an id of the object is written as a bare name: an enum value such as `sRGB`. A misspelt id is therefore reported by the checker as a value where a reference belongs (`member-kind`), not as an undefined reference.

## Graphs

A graph body is `() => { ... }`. Its statements:

| Resonite Code | TypeScript |
|---|---|
| `runs E` | `runs(E);` |
| `in name: T [= d]` | `const name = input<T>([d]);`, read as `name` |
| `let name = E` | `const name = E;` |
| a store written by steps | `let count = StoredValue<int>();`, written `count = 4` |
| `when E.Output { }` | `when(E.Output, () => { ... });` |
| `drive @id.M = E` | `drive(id.M, E);` |

Expressions:

| Resonite Code | TypeScript |
|---|---|
| `Type(Port = value)` | `Type({ Port: value })`, a generic node `Type<float3>({ ... })` |
| `name.Output` | the same |
| `$Path` | `$["Path"]` |
| `$(Path: T)` | `($["Path"] as T)`, for a variable the object does not declare |
| `!` `-` `*` `/` `%` `+` `-` `<` `<=` `>` `>=` `&&` `\|\|` `? :` | the same |
| `==`, `!=` | `===` or `==`, `!==` or `!=` |

Steps of a `when` block, an output block or a branch:

| Resonite Code | TypeScript |
|---|---|
| `Type(...)` | `Type({ ... });` |
| `Type(...) { Output { ... } }` | `Type({ ... }, { Output: () => { ... } });`, `{}` for a node with no inputs |
| `Type(...) as name` | `const name = Type({ ... });` |
| `Type(...) via Operation` | `via(Type({ ... }), "Operation", { Output: () => { ... } });`, `"*"` for the node's own operation |
| `target := value` | `target = value;`: `$["Path"]`, a `let` store, or a field `id.Member` |
| | `x += v`, `x -= v`, `x *= v`, `x /= v`, `x %= v` are `x := x op v`; `x++`, `x--` are `x := x + 1`, `x := x - 1` |
| `if c { } else if d { } else { }` | `if (c) { } else if (d) { } else { }` |
| `fire name [via Operation]` | `fire(name);`, `fire(name, "Operation");` |
| `emit Output` | `emit("Output");` |
| a `For` node | `for (let i = 0; i < count; i++) { ... }`: `For(Count = count) as i { LoopIteration { ... } }`, with `i` read as `i.Iteration`. The node takes the index's name unchanged, so two loops over the same index in one graph are the checker's `name-twice` at the second. |

Names in a graph are graph-wide, as in Resonite Code: a node named in one `when` block can be fired from another.

## Modules

A module is a function declaration at the top of the file. Its parameters are its inputs, its return type lists its outputs, and its last statement returns its data outputs:

```ts
function Snapped(value: float, step: float): { snapped: float } {
  return { snapped: Round_Float({ N: value / step }) * step };
}

function Delay(seconds: float = 1, held: Slot | null = unwired, Trigger: impulse): { Done: impulse } {
  when(Trigger, () => {
    DelayUpdatesOrSecondsFloat({ Duration: seconds }, {
      Next: () => { emit("Done"); },
    });
  });
}
```

An input typed `impulse` is an impulse input; a default is the input's default, `unwired` leaves the port at the node's own; `T | null` is `T?`. Impulse outputs are written first, then the module's body, then its data outputs. A use is a call, `Snapped({ value: 3, step: 0.5 }).snapped`, with impulse outputs as output blocks.

## Comments and imports

A `//` comment on its own line above a statement is carried into the Resonite Code above what that statement writes. `import` statements are read and ignored, so a file can import declarations for an editor.

## What is refused

The transpiler refuses, by name and at the line and column it stands, what ProtoFlux has no way to say and what is outside the subset. A refused file writes no Resonite Code.

| Code | Refused |
|---|---|
| `syntax` | text that does not parse as TypeScript |
| `unbounded-loop` | `while`, `do`, `for...of`, `for...in`, and any `for` but the counted one (from `0`, `i < count`, `i++` or `i += 1`, the body never writing `i`) |
| `recursion` | a module that uses itself, directly or through other modules: a module use is a copy of its nodes |
| `closure` | a function value anywhere but the body of `graph`, `when` or an output block; a body that takes parameters; a function declared inside a graph; a method in an object literal; a function type |
| `exception` | `throw`, `try` |
| `dynamic-property` | a property or variable path computed at run time: `$[path]` with a key that is not a string, `x[key]`, `{ [key]: v }` |
| `number` | a literal with digits its prefix does not allow (`0b2`), larger than any integer type, past the range of a double or too small for one |
| `reserved-name` | an id, node, input or output named with a Resonite Code keyword (`in`, `out`, `index`, `where`, ...) |
| `unknown-receiver` | `x.add(...)` and the like where `x` is not an object or slot declared above |
| `foreign-reference` | an id of another object used in an object's members or graphs, or any object's id in a top-level graph or module: `.rcode` ids reach only inside their own object |
| `unsupported-syntax` | everything else outside the subset, the construct named: classes, `this`, `switch`, `break`, `return` but a module's last, `**`, `??`, bitwise operators in a graph, template literals with substitutions, method calls, an index on anything but a reference's list, `new` but `new Map`, spreads, destructuring, `var`, `async`, `await`, optional chaining, type declarations |

`/` on two whole numbers gives a whole number in ProtoFlux and a fraction in TypeScript. It is written as it stands, with the warning `whole-division` at its line and column.

What ProtoFlux can say but the graph gets wrong (a missing runner, an unknown node, a type mismatch, a write to something that is not a store) is left to the checker, and comes back at the TypeScript line of the statement that wrote it.

## Positions

A refusal carries the line and column of the construct. A finding of the checker carries the line of the TypeScript statement its Resonite Code line came from, and that statement's first column: a statement over several lines is written as one Resonite Code line, so the finding points at the statement, not at the part of it.
