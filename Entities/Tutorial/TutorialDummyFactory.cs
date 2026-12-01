namespace MTile;

// Rehydrate dispatch for the tutorial Dummy props (Plans/TUTORIAL_PLAN.md). Returns null
// for any kind this parcel does not own; EntityFactory.Rehydrate tries the three in turn.
public static class TutorialDummyFactory
{
    public static Entity Rehydrate(in EntityData d, in BodyState body, HitIdAllocator hitIds)
    {
        return d.Kind switch
        {
            EntityKind.TutorialComboDummy  => TutorialComboDummy.FromState(in d, body.Position),
            EntityKind.TutorialShieldDummy => TutorialShieldDummy.FromState(in d, body.Position),
            EntityKind.TutorialThrowDummy  => TutorialThrowDummy.FromState(in d, body.Position),
            EntityKind.TutorialBouncePod   => TutorialBouncePod.FromState(in d, body.Position),
            EntityKind.TutorialRegrowPod   => TutorialRegrowPod.FromState(in d, body.Position),
            _ => null,
        };
    }
}
