 const functions = require("firebase-functions");
 const admin = require("firebase-admin");
 
 admin.initializeApp();
 
 /**
  * Cloud Function para criar um novo usuário na autenticação e no Firestore.
  * Apenas usuários autenticados que são administradores podem chamar esta função.
  */
 exports.createUser = functions.https.onCall(async (data, context) => {
   // 1. Verificação de permissão
   if (!context.auth) {
     throw new functions.https.HttpsError(
         "unauthenticated",
         "Você precisa estar autenticado para criar um usuário.",
     );
   }
 
   const adminUserDoc = await admin.firestore()
       .collection("usuarios")
       .doc(context.auth.uid)
       .get();
 
   const isAdmin = adminUserDoc.data()?.role === "admin" ||
                   context.auth.token.email === "t.i@bombasdieselbomdespacho.com.br";
 
   if (!isAdmin) {
     throw new functions.https.HttpsError(
         "permission-denied",
         "Você não tem permissão para criar usuários.",
     );
   }
 
   // 2. Validação dos dados recebidos
   const {email, password, displayName, role, isActive, canMove, canEditAssets} = data;
   if (!email || !password || !displayName) {
     throw new functions.https.HttpsError(
         "invalid-argument",
         "E-mail, senha e nome de exibição são obrigatórios.",
     );
   }
 
   try {
     // 3. Criar usuário no Firebase Authentication
     const userRecord = await admin.auth().createUser({
       email: email,
       password: password,
       displayName: displayName,
       emailVerified: false, // Opcional
       disabled: !isActive, // Desativa a conta se isActive for false
     });
 
     // 4. Criar documento correspondente no Firestore
     const userDoc = {
       uid: userRecord.uid,
       email: email,
       emailLower: email.toLowerCase(),
       displayName: displayName,
       role: role || "user",
       isActive: isActive !== false,
       canMove: canMove !== false,
       canEditAssets: canEditAssets !== false,
       createdAt: admin.firestore.FieldValue.serverTimestamp(),
       updatedAt: admin.firestore.FieldValue.serverTimestamp(),
       lastSignIn: null,
     };
 
     await admin.firestore().collection("usuarios").doc(userRecord.uid).set(userDoc);
 
     return {success: true, uid: userRecord.uid};
   } catch (error) {
     console.error("Erro ao criar usuário:", error);
     // Mapeia erros comuns do Firebase Auth para mensagens amigáveis
     if (error.code === "auth/email-already-exists") {
       throw new functions.https.HttpsError("already-exists", "Este e-mail já está em uso.");
     }
     throw new functions.https.HttpsError("internal", "Ocorreu um erro inesperado no servidor.");
   }
 });