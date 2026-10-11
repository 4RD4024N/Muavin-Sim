// The tire model vehicles drive on: the wheel-speed model, always - each wheel turning at its own
// speed, so wheels spin, lock and slide, and the grip comes from each tire's slip
// (VehicleWheel.TireSubstep, stepped by Vehicle.SolveTires). The classic one (every tire rolling with the road,
// pushing as hard as asked up to its grip) stays in the code for the remote peers' wheels, but
// is no longer a setting.
public static class TireModel
{
    public static bool Advanced => true;
}
