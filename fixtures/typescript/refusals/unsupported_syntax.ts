class Door {}
let loose = object("Loose");
const box = object("Box");
box.graph("Logic", () => {
  runs(HostUser());
  const power = 2 ** 8;
  const fallback = $["Box/Name"] ?? "none";
  const label = `count ${power}`;
  const self = this;
  when(ButtonEvents().Pressed, () => {
    switch (power) {
      case 1:
        StartAsyncTask();
    }
    Math.floor(2.5);
    return;
  });
});
