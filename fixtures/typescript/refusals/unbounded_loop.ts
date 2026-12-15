const box = object("Box");
box.graph("Logic", () => {
  runs(HostUser());
  when(ButtonEvents().Pressed, () => {
    while ($["Box/Open"]) {
      StartAsyncTask();
    }
    do {
      StartAsyncTask();
    } while (true);
    for (const item of items) {
      StartAsyncTask();
    }
    for (const key in table) {
      StartAsyncTask();
    }
    for (let i = 0; ; i++) {
      StartAsyncTask();
    }
    for (let i = 10; i > 0; i--) {
      StartAsyncTask();
    }
    for (let i = 0; i < 3; i++) {
      i = 2;
    }
  });
});
