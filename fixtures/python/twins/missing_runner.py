with graph("Loose"):
    with when(SecondsTimer(Interval=1).OnUpdate):
        StartAsyncTask()
    with when(FireOnTrue(Condition=True, OnlyForUser=GetActiveUserSelf()).OnChanged):
        StartAsyncTask()
