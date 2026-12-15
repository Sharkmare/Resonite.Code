const crate = object("Crate", { Scale: 2, Rotation: euler(0, 90, 0), Tag: "crate" });
crate.add(BoxCollider, { Size: float3(1, 1, 1), Type: Static, Mass: 3 });
const count = crate.add(ValueField<int>, { Value: -4 });
crate.add(ValueCopy<int>, { Source: count.Value, Target: shown.Value });
const shown = crate.add(ValueField<int>);
crate.slot("Lid", { OrderOffset: 2, Active: false });
