namespace Image2Pose.Pose;

public enum LandmarkKind
{
    Nose, LeftEye, RightEye, LeftEar, RightEar,
    LeftShoulder, RightShoulder, LeftElbow, RightElbow,
    LeftWrist, RightWrist, LeftHip, RightHip,
    LeftKnee, RightKnee, LeftAnkle, RightAnkle,
    LeftHeel, RightHeel, LeftFootIndex, RightFootIndex,
    LeftThumb, LeftIndex, LeftPinky, RightThumb, RightIndex, RightPinky
}

/// <summary>Normalized image-space landmark. X/Y are in [0,1], Z is relative depth.</summary>
public sealed record PoseLandmark(LandmarkKind Kind, float X, float Y, float Z, float Confidence);

public sealed record PoseEstimate(IReadOnlyList<PoseLandmark> Landmarks, int ImageWidth, int ImageHeight);
