// EmpujeSillas.cs - REDES-VR: lo agrega en Play CuerpoJugadorSillas al objeto del CharacterController
// (Unity solo envia OnControllerColliderHit a ese objeto). No se guarda en la escena.
using UnityEngine;

public class EmpujeSillas : MonoBehaviour
{
    CharacterController cc;

    void OnControllerColliderHit(ControllerColliderHit golpe)
    {
        var cuerpo = golpe.rigidbody;
        if (cuerpo == null || !cuerpo.TryGetComponent<SillaMovil>(out var silla)) return;
        if (cc == null) cc = GetComponent<CharacterController>();
        CuerpoJugadorSillas.Choque(silla, cc, golpe.moveDirection, golpe.point);
    }
}
