const thing = object("Thing", {
  Position: float3(16777217, 1e-50, -1e-400),
  Scale: -9223372036854775809,
});
thing.variable<double>("Thing/Tiny", 1e-400);
thing.variable<double>("Thing/Odd", 9007199254740993);
thing.variable<float>("Thing/Single", 0.1);
thing.graph("Logic", () => {
  const tiny = 1e-50;
  const gone = 1e-400;
  runs(HostUser());
  when(ButtonEvents().Pressed, () => {
    $["Thing/Single"] = tiny;
    $["Thing/Tiny"] = gone;
    $["Thing/Single"] = 16777217;
  });
});
