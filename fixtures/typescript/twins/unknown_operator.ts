const gate = object("Gate");
gate.variable<bool>("Gate/Open", false);
gate.variable<int>("Gate/Count", 0);
gate.variable<string>("Gate/Label", "");
gate.graph("Logic", () => {
  runs(HostUser());
  const both = $["Gate/Open"] + $["Gate/Open"];
  const text = $["Gate/Label"] - $["Gate/Label"];
  const sum = $["Gate/Count"] + 1;
  const joined = $["Gate/Label"] + $["Gate/Label"];
  const scaled = float3(1, 2, 3) * 2;
  const mixed = $["Gate/Count"] + 2.5;
  when(ButtonEvents().Pressed, () => {
    $["Gate/Count"] = sum;
  });
});
