# Resonite Code in Python

A subset of Python that turns into Resonite Code. `resonite-code transpile FILE.py` writes the `.rcode` text and checks it with the same checker as any `.rcode` file, so a Python file holds exactly when the Resonite Code it gives holds.

The lexer and parser are our own and no Python runtime is involved: nothing runs the file, imports are read and ignored, and only the constructs below mean anything.

```python
# A door that slides open when its button is pressed.
door = object("Sliding Door")
door.space("Door")
is_open = door.variable[bool]("Door/IsOpen", False)

panel = door.slot("Panel")
panel_mesh = panel.add(BoxMesh, Size=float3(1, 2, 0.05))
panel.add(MeshRenderer, Mesh=panel_mesh)

button = door.slot("Toggle Button", Position=float3(0.8, 1.2, 0))
press = button.add(TouchButton)

with door.slot("Logic").graph("Door Logic"):
    runs(HostUser())

    with when(ButtonEvents(Button=press).Pressed):
        var["Door/IsOpen"] = not var["Door/IsOpen"]

    drive(panel.Position, ValueSmoothLerp[float3](
        Input=float3(-1.05, 1, 0) if var["Door/IsOpen"] else float3(0, 1, 0),
        Speed=6,
    ))
```

[examples/python/sliding_door.py](../examples/python/sliding_door.py) is the whole door, the twin of [examples/sliding_door.rcode](../examples/sliding_door.rcode). Each example and fixture also has a [TypeScript twin](TYPESCRIPT.md), and both give the same `.rcode` text.

## Where Python and ProtoFlux differ

An operator that would mean something else in ProtoFlux than in Python is never passed through quietly. An error writes no `.rcode`.

| Python | Finding |
|---|---|
| `/` on two whole numbers, where Python gives a float and ProtoFlux drops the fraction | error `whole-division`: write a float operand, or `idiv(a, b)` |
| `/` where the types are not known | warning `whole-division` |
| `idiv(a, b)` | ProtoFlux's division of whole numbers: it drops the fraction towards zero, so `idiv(-7, 2)` is -3 where `-7 // 2` is -4. On other types an error |
| `%`, unless both operands are numbers written without a sign | warning `remainder-sign`: ProtoFlux takes the sign of the dividend, Python of the divisor |
| `and`, `or`, `not` on anything but `bool` | error `boolean-operands`: Python gives back an operand, ProtoFlux does not |
| `and`, `or`, `not` where the types are not known | warning `boolean-operands` |

`and` and `or` read their right side only when the left one does not settle the result, as Python does.

Dividing by zero raises nothing in ProtoFlux: the node gives the type's default, 0 for a number.

`//`, `**`, chained comparisons, `in` and `is` are refused.

## Objects

Objects are written flat, one statement per thing, each added to an object or slot named above it. The name a thing is bound to is its `as` id in Resonite Code, and every id is bound once in the file.

| Resonite Code | Python |
|---|---|
| `object N as id { }` | `id = object("N")`, slot properties as named arguments: `object("N", Scale=2)` |
| `slot N as id { }` | `id = parent.slot("N")`, or `parent.slot("N", Position=float3(0, 1, 0))` |
| slot property | the named arguments of `object` or `slot`, or `id.Position = float3(...)` |
| `T as id { M = v }` | `id = parent.add(T, M=v)`; a generic component is `parent.add(ValueField[int], ...)` |
| `space N as id` | `parent.space("N")` |
| `var P: T = v as id` | `id = parent.variable[T]("P", v)` |
| `external id: T = "Path" where M = v index 2` | `id = object.external(T, "Path", where={"M": v}, index=2)`; only on the object itself |
| `graph N as id { }` | `with parent.graph("N"):`, or `with graph("N"):` at the top of the file |

## Values

| Resonite Code | Python |
|---|---|
| `@id`, `@id.Member`, `@id.List[N].Member` | `id`, `id.Member`, `id.List[N].Member` |
| `float3(1, 2, 3)`, `colorX(...)` | the same call, arguments by position |
| structure `{ A = 1; B = 2 }` | `struct(A=1, B=2)` |
| dictionary `{ Hips: @hips }` | `{Hips: hips}` |
| list `[a, b]` | `[a, b]` |
| `typeof(T)` | `typeof(T)`, `typeof(ValueField[int])` |
| enum | the bare name |
| `null`, `true`, `false` | `None`, `True`, `False` |
| strings | `"..."`, `'...'`, triple quotes, or an f-string with no substitution |

A name that is not an id of the object is written as a bare name, an enum value such as `sRGB`, so a misspelt id is reported by the checker as `member-kind`.

## Graphs

The indented block of a `with ... graph("N"):` is the graph.

| Resonite Code | Python |
|---|---|
| `runs E` | `runs(E)` |
| `in name: T [= d]` | `name = input[T]([d])` |
| `let name = E` | `name = E` |
| `when E.Output { }` | `with when(E.Output):` |
| `drive @id.M = E` | `drive(id.M, E)` |
| `Type<T>(Port = value)` | `Type[T](Port=value)` |
| `$Path`, `$(Path: T)` | `var["Path"]`, `var["Path", T]` |
| `c ? a : b` | `a if c else b` |
| `!`, `&&`, `\|\|` | `not`, `and`, `or` |

Steps of a `when` block, an output block or a branch:

| Resonite Code | Python |
|---|---|
| `Type(...)` | `Type(...)` |
| `Type(...) as name { Output { ... } }` | `with Type(...) as name:` holding one `with name.Output:` per output block; `as _` leaves the node unnamed |
| `Type(...) as name` | `name = Type(...)` |
| `Type(...) via Operation` | `via(Type(...), "Operation")` |
| `target := value` | `target = value`: `var["Path"]`, a store, or a field `id.Member` |
| `target := target op value` | `target += value` and the like |
| `if`, `else if`, `else` | `if`, `elif`, `else` |
| `fire name [via Operation]` | `fire(name)`, `fire(name, "Operation")` |
| `emit Output` | `emit("Output")` |
| a `For` node | `for i in range(count):`, with `i` read as `i.Iteration` |

`range` takes a count, `range(0, count)` or `range(0, count, 1)`: the For node counts from 0 by 1. A count below 1 runs no iteration. `else` on a `for` is refused.

### Names and stores

A name is bound once: it names a node. A later `=` or `+=` inside a `when` block is a write, and only a store takes one: a dynamic variable (`var["Path"]`), a field (`id.Member`), or a name bound to `StoredValue`, `LocalValue` or another variable node. A write to any other name is the checker's `write-target`. Nothing turns a name into a store by itself, since that would decide where the state lives.

```python
count = StoredValue[int]()
with when(ButtonEvents().Pressed):
    count = 4
```

## Modules

A module is a `def` at the top of the file. Its parameters are its inputs, its return annotation lists its outputs, and its last statement returns its data outputs:

```python
def Snapped(value: float, step: float) -> {"snapped": float}:
    return {"snapped": Round_Float(N=value / step) * step}


def Delay(seconds: float = 1, *, Trigger: impulse) -> {"Done": impulse}:
    with when(Trigger):
        with DelayUpdatesOrSecondsFloat(Duration=seconds) as delay:
            with delay.Next:
                emit("Done")
```

An input typed `impulse` is an impulse input; `unwired` as a default leaves the port at the node's own; `T | None` is `T?`. A `*` before an input without a default keeps the file valid Python. A use is a call, `Snapped(value=3, step=0.5).snapped`.

## Comments

A `#` comment on its own line above a statement is carried into the Resonite Code above what that statement writes.

## What is refused

A refused file writes no Resonite Code. The codes are those of [TypeScript](TYPESCRIPT.md#what-is-refused); in Python they stand for:

| Code | Refused |
|---|---|
| `syntax` | text that does not parse, or indentation that matches no block |
| `unbounded-loop` | `while`, and a `for` over anything but `range` |
| `recursion` | a module that uses itself, directly or through other modules |
| `closure` | `lambda`, a `def` inside a graph |
| `exception` | `try`, `raise` |
| `dynamic-property` | a variable path or key computed at run time |
| `number` | a literal with digits its prefix does not allow (`0b2`), larger than any integer type, past the range of a double or too small for one |
| `reserved-name` | an id, node, input or output named with a Resonite Code keyword (`slot`, `out`, `index`, ...) |
| `unknown-receiver` | `x.add(...)` where `x` is not an object or slot declared above |
| `foreign-reference` | an id of another object, or any object's id in a top-level graph or module |
| `unsupported-syntax` | everything else outside the subset, the construct named: `class`, decorators, `break`, `continue`, `match`, `global`, `del`, `assert`, `async`, `await`, `yield`, `//`, `**`, slices, comprehensions, tuples, chained comparisons, f-strings with substitutions, annotated assignments, `with` over anything else |

What ProtoFlux can say but the graph gets wrong is left to the checker.

## Positions

A refusal and a finding about an operator carry the line and column of the construct. A finding of the checker carries the line of the Python statement its Resonite Code line came from, and that statement's first column.
