using UnityEngine;

[RequireComponent(typeof(CharacterController))]
public class G7PlayerLocomotionAnimator : MonoBehaviour
{
    private static readonly int SpeedParameter = Animator.StringToHash("Speed");
    private static readonly int IsGroundedParameter = Animator.StringToHash("IsGrounded");

    private Animator animator;
    private CharacterController characterController;

    private void Awake()
    {
        animator = GetComponent<Animator>();
        characterController = GetComponent<CharacterController>();

        if (animator == null)
        {
            Debug.LogWarning($"{nameof(G7PlayerLocomotionAnimator)} on {name} requires an Animator.", this);
        }
    }

    public bool EnableForAppliedAvatar(GameObject avatarModel)
    {
        if (avatarModel == null) return false;

        DisableCameraHeadTracking(avatarModel);

        Animator playerAnimator = GetComponent<Animator>();
        if (playerAnimator == null) playerAnimator = GetComponentInParent<Animator>();
        if (playerAnimator == null) playerAnimator = animator;
        if (playerAnimator == null) playerAnimator = GetComponentInChildren<Animator>(true);
        if (playerAnimator != null) animator = playerAnimator;
        if (characterController == null) characterController = GetComponent<CharacterController>();

        if (playerAnimator == null)
        {
            Debug.LogWarning(
                $"{nameof(G7PlayerLocomotionAnimator)} on {name} kept its Animator disabled because no source Animator/Controller was found.",
                this);
            return false;
        }

        if (!HasCompatibleRig(avatarModel, playerAnimator))
        {
            playerAnimator.enabled = false;
            Debug.LogWarning(
                $"{nameof(G7PlayerLocomotionAnimator)} on {name} kept its Animator disabled because the applied avatar does not have a compatible humanoid rig.",
                this);
            return false;
        }

        Animator appliedAnimator = avatarModel.GetComponent<Animator>();
        if (appliedAnimator == null)
            appliedAnimator = avatarModel.AddComponent<Animator>();

        // Prefer the applied model's own valid humanoid avatar so the rig
        // binds to its own bones; the player animator's avatar is only a
        // fallback (it is bound to the default model's bone paths, which
        // leaves downloaded models in T-pose).
        Avatar appliedAvatar = appliedAnimator.avatar;
        if (appliedAvatar == null || !appliedAvatar.isValid || !appliedAvatar.isHuman)
            appliedAvatar = playerAnimator.avatar;
        appliedAnimator.avatar = appliedAvatar;
        appliedAnimator.runtimeAnimatorController = playerAnimator.runtimeAnimatorController;
        appliedAnimator.applyRootMotion = false;
        appliedAnimator.cullingMode = AnimatorCullingMode.AlwaysAnimate;

        foreach (Animator extraAnimator in avatarModel.GetComponentsInChildren<Animator>(true))
        {
            if (extraAnimator != null && extraAnimator != appliedAnimator)
                extraAnimator.enabled = false;
        }

        playerAnimator.enabled = false;
        animator = appliedAnimator;
        appliedAnimator.enabled = true;
        appliedAnimator.Rebind();

        Transform hips = appliedAnimator.GetBoneTransform(HumanBodyBones.Hips);
        if (hips == null || !hips.IsChildOf(avatarModel.transform))
        {
            appliedAnimator.enabled = false;
            animator = playerAnimator;
            Debug.LogWarning(
                $"{nameof(G7PlayerLocomotionAnimator)} on {name} kept its Animator disabled because the applied avatar has no bound Hips bone.",
                this);
            return false;
        }

        // Idle, grounded pose immediately after apply so the newly chosen avatar
        // is shown arms-down even before the first movement update.
        appliedAnimator.SetFloat(SpeedParameter, 0f);
        appliedAnimator.SetBool(IsGroundedParameter, true);
        appliedAnimator.Update(0f);
        return true;
    }

    private static void DisableCameraHeadTracking(GameObject avatarModel)
    {
        if (avatarModel == null) return;

        Invector.vCharacterController.vHeadTrack[] headTracks =
            avatarModel.GetComponentsInChildren<Invector.vCharacterController.vHeadTrack>(true);
        foreach (Invector.vCharacterController.vHeadTrack headTrack in headTracks)
        {
            headTrack.followCamera = false;
            headTrack.enabled = false;
        }
    }

    private void LateUpdate()
    {
        if (animator == null || !animator.enabled) return;

        bool isGrounded = characterController == null || characterController.isGrounded;
        float horizontalSpeed = 0f;
        if (characterController != null)
        {
            Vector3 velocity = characterController.velocity;
            if (!isGrounded && Mathf.Abs(velocity.y) < 0.05f)
                isGrounded = true;

            velocity.y = 0f;
            horizontalSpeed = velocity.magnitude;
            if (horizontalSpeed < 0.01f) horizontalSpeed = 0f;
        }

        animator.SetBool(IsGroundedParameter, isGrounded);
        animator.SetFloat(SpeedParameter, horizontalSpeed);
    }

    private bool HasCompatibleRig(GameObject avatarModel, Animator sourceAnimator)
    {
        if (avatarModel == null ||
            sourceAnimator == null ||
            sourceAnimator.avatar == null ||
            !sourceAnimator.avatar.isValid ||
            !sourceAnimator.avatar.isHuman ||
            sourceAnimator.runtimeAnimatorController == null ||
            !HasParameter(sourceAnimator, SpeedParameter, AnimatorControllerParameterType.Float) ||
            !HasParameter(sourceAnimator, IsGroundedParameter, AnimatorControllerParameterType.Bool))
        {
            return false;
        }

        SkinnedMeshRenderer[] renderers =
            avatarModel.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        foreach (SkinnedMeshRenderer renderer in renderers)
        {
            if (renderer == null ||
                renderer.sharedMesh == null ||
                renderer.bones == null ||
                renderer.bones.Length == 0)
            {
                continue;
            }

            if (renderer.rootBone != null && renderer.rootBone.IsChildOf(avatarModel.transform))
                return true;

            foreach (Transform bone in renderer.bones)
            {
                if (bone != null && bone.IsChildOf(avatarModel.transform))
                    return true;
            }
        }

        return false;
    }

    private bool HasParameter(Animator targetAnimator, int nameHash, AnimatorControllerParameterType type)
    {
        foreach (AnimatorControllerParameter parameter in targetAnimator.parameters)
        {
            if (parameter.nameHash == nameHash && parameter.type == type)
                return true;
        }

        return false;
    }
}
