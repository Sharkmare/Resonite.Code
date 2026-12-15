const shelf = object("Shelf");
const board = shelf.add(BoxMesh);
const lamp = object("Lamp");
lamp.add(MeshRenderer, { Mesh: board });
lamp.graph("Logic", () => {
  runs(HostUser());
  drive(board.Size, float3(1, 1, 1));
});
graph("Loose", () => {
  runs(HostUser());
  drive(lamp.Position, float3(0, 1, 0));
});
