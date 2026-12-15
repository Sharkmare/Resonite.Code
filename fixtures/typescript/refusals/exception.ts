const box = object("Box");
box.graph("Logic", () => {
  runs(HostUser());
  when(ButtonEvents().Pressed, () => {
    try {
      StartAsyncTask();
    } catch (error) {
      StartAsyncTask();
    }
    throw "the box is shut";
  });
});
