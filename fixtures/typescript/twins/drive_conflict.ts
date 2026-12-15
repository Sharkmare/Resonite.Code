const thing = object("Thing");
const source = thing.add(ValueField<float3>);
thing.add(ValueCopy<float3>, { Source: source.Value, Target: thing.Position });
thing.graph("Mover", () => {
  runs(HostUser());
  drive(thing.Position, float3(0, 1, 0));
});
