graph("Loose", () => {
  runs(HostUser());
  const button = ButtonEvents();
  const spot = button.GlobalPosition;
  when(button.Clicked, () => {
    StartAsyncTask({}, {
      Done: () => {},
    });
  });
});
