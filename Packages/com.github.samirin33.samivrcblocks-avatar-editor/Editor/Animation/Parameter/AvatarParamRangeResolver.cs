using System.Collections.Generic;
using UnityEngine;

namespace Samirin33.AvatarEditor.Animation.Editor
{
    public static class AvatarParamRangeResolver
    {
        static readonly HashSet<string> SignedV2Params = new HashSet<string>
        {
            "v2/EyeLeftX", "v2/EyeLeftY", "v2/EyeRightX", "v2/EyeRightY",
            "v2/EyeX", "v2/EyeY", "v2/JawX", "v2/JawZ",
            "v2/MouthUpperX", "v2/MouthLowerX", "v2/MouthX",
            "v2/TongueX", "v2/TongueY", "v2/TongueArchY",
            "v2/TongueShape", "v2/CheekPuffSuckRight", "v2/CheekPuffSuckLeft",
            "v2/CheekPuffSuck", "v2/BrowExpressionRight", "v2/BrowExpressionLeft",
            "v2/BrowExpression", "v2/SmileFrownRight", "v2/SmileFrownLeft",
            "v2/SmileFrown", "v2/SmileSadRight", "v2/SmileSadLeft",
            "v2/SmileSad",
        };

        public static string GetRangeText(AvatarParamDef param)
        {
            if (!string.IsNullOrEmpty(param.Range))
                return param.Range;

            string name = param.Name;
            switch (name)
            {
                case "IsLocal":
                case "Grounded":
                case "Seated":
                case "AFK":
                case "MuteSelf":
                case "InStation":
                case "Earmuffs":
                case "IsOnFriendsList":
                case "IsAnimatorEnabled":
                case "ScaleModified":
                case "EyeTrackingActive":
                case "ExpressionTrackingActive":
                case "LipTrackingActive":
                    return "true / false";
                case "PreviewMode":
                    return "0 / 1";
                case "Viseme":
                    return "0-14 (Oculus viseme) / 0-100 (Jawbone/Jawflap)";
                case "GestureLeft":
                case "GestureRight":
                    return "0 ~ 7";
                case "GestureLeftWeight":
                case "GestureRightWeight":
                case "Voice":
                case "Upright":
                case "EyeHeightAsPercent":
                    return "0.0 ~ 1.0";
                case "VRMode":
                    return "0 / 1";
                case "TrackingType":
                    return "0, 1, 2, 3, 4, 6";
            }

            if (name.StartsWith("v2/"))
            {
                if (name == "v2/EyeLid" || name == "v2/EyeLidLeft" || name == "v2/EyeLidRight")
                    return "0.0 ~ 1.0 (0.0 ~ 0.75=Open, 0.75 ~ 1.0=Widen)";

                return SignedV2Params.Contains(name) ? "-1.0 ~ 1.0" : "0.0 ~ 1.0";
            }

            if (param.Type == AnimatorControllerParameterType.Bool)
                return "true / false";
            if (param.Type == AnimatorControllerParameterType.Float)
                return "仕様依存 (通常 0.0 ~ 1.0)";
            if (param.Type == AnimatorControllerParameterType.Int)
                return "仕様依存";

            return "-";
        }
    }
}
