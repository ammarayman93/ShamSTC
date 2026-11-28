#!/bin/bash
echo "جاري تنظيف الملفات المكررة في Frontend..."
rm -rf frontend/dist
cd frontend/src
find pages -name "*.js" -type f -delete
find components -name "*.js" -type f -delete
find context -name "*.js" -type f -delete
find services -name "*.js" -type f -delete
find api -name "*.js" -type f -delete
cd ../..
echo "تم التنظيف بنجاح!"
