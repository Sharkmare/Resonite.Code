const box = object("Box");
const field = box.add(ValueField<int>);
box.graph("Logic", () => {
  runs(HostUser());
  const path = "Box/Count";
  const member = "Value";
  when(ButtonEvents().Pressed, () => {
    $[path] = 3;
    field[member] = 4;
  });
});
box.add(ValueField<int>, { [member]: 5 });
