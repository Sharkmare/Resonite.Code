const thing = object("Thing");
thing.variable<int>("Game/Score", 0);
const board = thing.slot("Board");
board.variable<int>("Game/Score", 1);
