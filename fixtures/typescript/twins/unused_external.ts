const thing = object("Thing");
const shared_mesh = thing.external(BoxMesh, "Root/Assets");
const spare = thing.external(Slot, "Root/Spare");
thing.add(MeshRenderer, { Mesh: shared_mesh });
