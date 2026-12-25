first = object("First")
mesh = first.add(BoxMesh)
second = object("Second")
second.add(MeshRenderer, Mesh=mesh)
