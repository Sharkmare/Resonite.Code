const box = object("Box");
box.variable<int>("Box/Count", 7);
box.variable<float>("Box/Ratio", 0);
box.graph("Logic", () => {
  runs(HostUser());
  const whole = $["Box/Count"] / 2;
  const literal = 7 / 2;
  const fraction = $["Box/Count"] / 2.0;
  const rest = $["Box/Count"] % 3;
  when(ButtonEvents().Pressed, () => {
    $["Box/Count"] /= 2;
  });
});
