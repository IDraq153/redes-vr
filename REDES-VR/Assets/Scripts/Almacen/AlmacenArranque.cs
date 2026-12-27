// AlmacenArranque.cs - REDES-VR: al dar Play carga el montaje guardado. Va en /Almacen/Racks (lo pone el menu).
using UnityEngine;

public class AlmacenArranque : MonoBehaviour
{
    async void Start()
    {
        await Awaitable.FixedUpdateAsync();      // los equipos ya pasaron por su Start
        if (this != null) AlmacenPersistencia.Cargar();
    }
}
