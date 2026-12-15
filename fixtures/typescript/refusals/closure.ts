const box = object("Box");
const press = box.add(TouchButton);
box.graph("Logic", () => {
  runs(HostUser());
  const double = (value: float) => value * 2;
  const triple = function (value: float) { return value * 3; };
  function helper() {
    StartAsyncTask();
  }
  when(ButtonEvents({ Button: press }).Pressed, (event) => {
    StartAsyncTask();
  });
  when(ButtonEvents({ Button: press }).Pressed, () => {
    StartAsyncTask({}, { TaskStart: (task) => {} });
  });
});
box.add(ValueField<int>, { Value: () => 3 });
