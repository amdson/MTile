namespace MTile;

// Rehydrate dispatch for the tutorial Trap props (Plans/TUTORIAL_PLAN.md). Returns null
// for any kind this parcel does not own; EntityFactory.Rehydrate tries the three in turn.
// Emitters rebuild from their constructor parameters (stored in EntityData.Tutorial) and
// RestoreState overwrites the runtime fields; projectiles rebuild from the body's
// velocity and EntityData.HitId.
public static class TutorialTrapFactory
{
    public static Entity Rehydrate(in EntityData d, in BodyState body, HitIdAllocator hitIds)
    {
        return d.Kind switch
        {
            EntityKind.TutorialDartTrap   => TutorialDartTrap.FromState(in d, body.Position),
            EntityKind.TutorialDart       => new TutorialDart(body.Position, body.Velocity, d.HitId),
            EntityKind.TutorialGrapeshot  => TutorialGrapeshot.FromState(in d, body.Position),
            EntityKind.TutorialPellet     => new TutorialPellet(body.Position, body.Velocity, d.HitId),
            _ => null,
        };
    }
}
