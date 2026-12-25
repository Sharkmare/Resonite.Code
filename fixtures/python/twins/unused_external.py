thing = object("Thing")
shared_mesh = thing.external(BoxMesh, "Root/Assets")
spare = thing.external(Slot, "Root/Spare")
thing.add(MeshRenderer, Mesh=shared_mesh)
