const lamp = object("Lamp");
lamp.variable<bool>("Lamp/On", false);
lamp.variable<float>("Lamp/Level", 0);
lamp.graph("Logic", () => {
  runs(HostUser());
  const smooth = ValueSmoothLerp<float3>({ Input: $["Lamp/On"], Speed: $["Lamp/Level"] });
  const rounded = Round_Float({ N: $["Lamp/On"] });
  const fine = Round_Float({ N: $["Lamp/Level"] });
  when(ButtonEvents().Pressed, () => {
    If({ Condition: rounded }, { OnTrue: () => { $["Lamp/Level"] = fine; } });
  });
});
