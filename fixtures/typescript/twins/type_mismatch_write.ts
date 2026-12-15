const counter = object("Counter");
counter.variable<int>("Counter/Count", 0);
counter.variable<float>("Counter/Ratio", 0);
counter.variable<string>("Counter/Name", "");
const display = counter.slot("Display");
counter.graph("Logic", () => {
  runs(HostUser());
  let stored = StoredValue<bool>();
  when(ButtonEvents().Pressed, () => {
    $["Counter/Count"] = $["Counter/Ratio"];
    $["Counter/Ratio"] = $["Counter/Count"];
    stored = $["Counter/Name"];
    display.Active = $["Counter/Count"];
  });
  drive(display.Position, $["Counter/Ratio"]);
});
